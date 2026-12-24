using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Auth;

public static class AuthExtensions
{
    /// <summary>
    /// Validates JWT signatures against the provider's JWKs and closes every endpoint
    /// that is not explicitly marked with AllowAnonymous.
    /// </summary>
    public static IServiceCollection AddJwtAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var auth = configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
        ArgumentException.ThrowIfNullOrEmpty(auth.Authority, "Auth:Authority");
        ArgumentException.ThrowIfNullOrEmpty(auth.Audience, "Auth:Audience");

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = auth.Authority;
                options.Audience = auth.Audience;
                // The provider is reached over plain HTTP inside docker compose and the cluster.
                options.RequireHttpsMetadata = auth.Authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                options.MapInboundClaims = false;
                // How often an unknown signing key may trigger a new JWKs request.
                options.RefreshInterval = TimeSpan.FromSeconds(30);
                options.TokenValidationParameters.NameClaimType = auth.UsernameClaim;
                options.TokenValidationParameters.ClockSkew = auth.ClockSkew;
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireClaim(auth.UsernameClaim)
                .Build());

        services.AddHostedService<JwksWarmup>();
        return services;
    }

    public static string Username(this ClaimsPrincipal user) =>
        user.Identity?.Name ?? throw new InvalidOperationException("The token has no username claim");
}
