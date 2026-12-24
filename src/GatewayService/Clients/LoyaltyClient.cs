using GatewayService.Models;
using GatewayService.Resilience;

namespace GatewayService.Clients;

public class LoyaltyClient(HttpClient http, ServiceBreakers breakers)
{
    private const string Service = ServiceBreakers.LoyaltyName;

    public Task<LoyaltyInfoResponse> GetAsync(string token) =>
        breakers.Loyalty.ExecuteAsync(() => SendAsync(HttpMethod.Get, "/api/v1/loyalty", token));

    public Task<LoyaltyInfoResponse> IncrementAsync(string token) =>
        ServiceFailure.Wrap(Service, () => SendAsync(HttpMethod.Post, "/api/v1/loyalty/increment", token));

    public Task<LoyaltyInfoResponse> DecrementAsync(string token) =>
        ServiceFailure.Wrap(Service, () => SendAsync(HttpMethod.Post, "/api/v1/loyalty/decrement", token));

    private async Task<LoyaltyInfoResponse> SendAsync(HttpMethod method, string url, string token)
    {
        using var request = BearerRequest.Create(method, url, token);

        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoyaltyInfoResponse>())!;
    }
}
