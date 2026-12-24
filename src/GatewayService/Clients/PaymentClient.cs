using GatewayService.Models;
using GatewayService.Resilience;

namespace GatewayService.Clients;

public class PaymentClient(HttpClient http, ServiceBreakers breakers)
{
    private const string Service = ServiceBreakers.PaymentName;

    public Task<PaymentDto> GetAsync(Guid paymentUid, string token) =>
        breakers.Payment.ExecuteAsync(async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Get, $"/api/v1/payments/{paymentUid}", token);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PaymentDto>())!;
        });

    public Task<PaymentDto> CreateAsync(int price, string token) =>
        ServiceFailure.Wrap(Service, async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Post, "/api/v1/payments", token, new { price });
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PaymentDto>())!;
        });

    public Task CancelAsync(Guid paymentUid, string token) =>
        ServiceFailure.Wrap(Service, async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Delete, $"/api/v1/payments/{paymentUid}", token);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
        });
}
