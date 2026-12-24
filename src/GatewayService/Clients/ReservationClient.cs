using System.Net;
using GatewayService.Models;
using GatewayService.Resilience;

namespace GatewayService.Clients;

public class ReservationClient(HttpClient http, ServiceBreakers breakers)
{
    private const string Service = ServiceBreakers.ReservationName;
    private CircuitBreaker Breaker => breakers.Reservation;

    public Task<PaginationResponse> GetHotelsAsync(int page, int size, string token) =>
        Breaker.ExecuteAsync(async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Get, $"/api/v1/hotels?page={page}&size={size}", token);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PaginationResponse>())!;
        });

    public Task<HotelResponse?> GetHotelAsync(Guid hotelUid, string token) =>
        Breaker.ExecuteAsync(async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Get, $"/api/v1/hotels/{hotelUid}", token);
            using var response = await http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<HotelResponse>();
        });

    public Task<List<ReservationDto>> GetReservationsAsync(string token) =>
        Breaker.ExecuteAsync(async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Get, "/api/v1/reservations", token);

            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<List<ReservationDto>>())!;
        });

    public Task<ReservationDto?> GetReservationAsync(Guid reservationUid, string token) =>
        Breaker.ExecuteAsync(async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Get, $"/api/v1/reservations/{reservationUid}", token);

            using var response = await http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ReservationDto>();
        });

    public Task<ReservationDto> CreateReservationAsync(string token, CreateReservationDto body) =>
        ServiceFailure.Wrap(Service, async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Post, "/api/v1/reservations", token, body);

            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<ReservationDto>())!;
        });

    public Task CancelReservationAsync(Guid reservationUid, string token) =>
        ServiceFailure.Wrap(Service, async () =>
        {
            using var request = BearerRequest.Create(HttpMethod.Delete, $"/api/v1/reservations/{reservationUid}", token);

            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
        });
}
