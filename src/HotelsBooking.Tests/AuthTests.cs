using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Auth;
using GatewayService.Clients;
using GatewayService.Controllers;
using GatewayService.Models;
using GatewayService.Resilience;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace HotelsBooking.Tests;

/// <summary>Real HTTP pipeline of the gateway routes; only the provider's JWKs are replaced with a local key.</summary>
public sealed class AuthTests : IAsyncLifetime
{
    private const string Issuer = "http://keycloak.test/realms/hotels";
    private const string Audience = "hotels-api";

    private static readonly RsaSecurityKey ProviderKey = new(RSA.Create(2048)) { KeyId = "provider" };
    private static readonly RsaSecurityKey ForeignKey = new(RSA.Create(2048)) { KeyId = "provider" };

    private readonly FakeService _reservation = new("reservation:8070");
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _reservation.On(HttpMethod.Get, "/api/v1/hotels", new PaginationResponse(1, 10, 0, []));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = Issuer,
            ["Auth:Audience"] = Audience,
            // As on the gateway. Set here because the test folder holds appsettings.json of an internal service.
            ["Auth:ClockSkew"] = "00:00:00"
        });

        builder.Services.AddControllers().AddApplicationPart(typeof(GatewayController).Assembly);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ServiceBreakers>();
        builder.Services.AddSingleton<RetryQueue>();
        builder.Services.AddTransient(sp => new ReservationClient(_reservation.CreateClient(), sp.GetRequiredService<ServiceBreakers>()));
        builder.Services.AddTransient(sp => new PaymentClient(new FakeService("payment").CreateClient(), sp.GetRequiredService<ServiceBreakers>()));
        builder.Services.AddTransient(sp => new LoyaltyClient(new FakeService("loyalty").CreateClient(), sp.GetRequiredService<ServiceBreakers>()));

        builder.Services.AddJwtAuth(builder.Configuration);
        var provider = new OpenIdConnectConfiguration { Issuer = Issuer };
        provider.SigningKeys.Add(ProviderKey);
        builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,
            o => o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(provider));

        _app = builder.Build();
        _app.MapControllers();
        _app.MapGet("/manage/health", () => Results.Ok()).AllowAnonymous();
        _app.MapGet("/whoami", (ClaimsPrincipal user) => user.Username());
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static string Token(
        SecurityKey? key = null, string issuer = Issuer, string audience = Audience, int expiresInSeconds = 300,
        string? username = "test-max")
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = now.AddHours(-1),
            IssuedAt = now.AddHours(-1),
            Expires = now.AddSeconds(expiresInSeconds),
            Claims = username is null ? [] : new Dictionary<string, object> { ["preferred_username"] = username },
            SigningCredentials = new SigningCredentials(key ?? ProviderKey, SecurityAlgorithms.RsaSha256)
        });
    }

    private async Task<HttpResponseMessage> Send(string method, string path, string? token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }

    [Theory]
    [InlineData("GET", "/api/v1/hotels")]
    [InlineData("GET", "/api/v1/me")]
    [InlineData("GET", "/api/v1/loyalty")]
    [InlineData("GET", "/api/v1/reservations")]
    [InlineData("POST", "/api/v1/reservations")]
    [InlineData("GET", "/api/v1/reservations/7d3c1a5e-2f4b-4e8a-9c61-0b8e5f2a9d47")]
    [InlineData("DELETE", "/api/v1/reservations/7d3c1a5e-2f4b-4e8a-9c61-0b8e5f2a9d47")]
    public async Task NoToken_Unauthorized(string method, string path)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(method, path, null)).StatusCode);
    }

    [Fact]
    public async Task Health_IsOpen()
    {
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/manage/health", null)).StatusCode);
    }

    [Fact]
    public async Task ValidToken_RequestPassesAndUserComesFromToken()
    {
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/api/v1/hotels", Token())).StatusCode);
        Assert.Equal("test-max", await (await Send("GET", "/whoami", Token())).Content.ReadAsStringAsync());
    }

    public static TheoryData<string, string> InvalidTokens => new()
    {
        { "expired", Token(expiresInSeconds: -5) },
        { "foreign key", Token(key: ForeignKey) },
        { "foreign issuer", Token(issuer: "http://evil.test") },
        { "foreign audience", Token(audience: "other-api") },
        { "garbage", "not-a-jwt" }
    };

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public async Task InvalidToken_Unauthorized(string reason, string token)
    {
        var response = await Send("GET", "/api/v1/hotels", token);

        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{reason}: {response.StatusCode}");
        Assert.Empty(_reservation.Requests);
    }

    [Fact]
    public async Task TokenWithoutUsername_Forbidden()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("GET", "/api/v1/hotels", Token(username: null))).StatusCode);
    }
}
