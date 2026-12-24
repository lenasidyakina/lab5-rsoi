using System.Net.Http.Headers;
using Auth;
using GatewayService.Clients;
using GatewayService.Domain;
using GatewayService.Models;
using GatewayService.Resilience;
using Microsoft.AspNetCore.Mvc;

namespace GatewayService.Controllers;

[ApiController]
[Route("api/v1")]
public class GatewayController(
    ReservationClient reservationClient,
    PaymentClient paymentClient,
    LoyaltyClient loyaltyClient,
    RetryQueue retryQueue,
    ILogger<GatewayController> logger) : ControllerBase
{
    // Already validated by the authentication middleware; the internal services validate it again.
    private string Token => AuthenticationHeaderValue.Parse(Request.Headers.Authorization!).Parameter!;

    [HttpGet("hotels")]
    public async Task<ActionResult<PaginationResponse>> GetHotels([FromQuery] int page = 1, [FromQuery] int size = 10)
    {
        return Ok(await reservationClient.GetHotelsAsync(page, size, Token));
    }

    [HttpGet("me")]
    public async Task<ActionResult<UserInfoResponse>> GetMe()
    {
        var reservations = await GetUserReservationsAsync(Token);
        var loyalty = await GetLoyaltyOrFallbackAsync(Token);
        return Ok(new UserInfoResponse(reservations, loyalty));
    }

    [HttpGet("reservations")]
    public async Task<ActionResult<List<ReservationResponse>>> GetReservations()
    {
        return Ok(await GetUserReservationsAsync(Token));
    }

    [HttpGet("reservations/{reservationUid:guid}")]
    public async Task<ActionResult<ReservationResponse>> GetReservation(Guid reservationUid)
    {
        var reservation = await reservationClient.GetReservationAsync(reservationUid, Token);
        if (reservation is null)
            return NotFound(new ErrorResponse("Reservation not found"));

        return Ok(ToResponse(reservation, await GetPaymentOrFallbackAsync(reservation.PaymentUid, Token)));
    }

    [HttpPost("reservations")]
    public async Task<ActionResult<CreateReservationResponse>> CreateReservation([FromBody] CreateReservationRequest request)
    {
        if (request.EndDate <= request.StartDate)
            return BadRequest(new ValidationErrorResponse("Validation failed",
                [new ErrorDescription("endDate", "endDate must be after startDate")]));

        var hotel = await reservationClient.GetHotelAsync(request.HotelUid, Token);
        if (hotel is null)
            return NotFound(new ErrorResponse("Hotel not found"));

        await retryQueue.ProcessAsync();
        var loyalty = await loyaltyClient.GetAsync(Token);
        var price = Pricing.Calculate(hotel.Price, Pricing.Nights(request.StartDate, request.EndDate), loyalty.Discount);

        var payment = await paymentClient.CreateAsync(price, Token);

        try
        {
            await loyaltyClient.IncrementAsync(Token);
        }
        catch (ServiceUnavailableException)
        {
            await CancelPaymentOrEnqueueAsync(payment.PaymentUid, Token);
            throw;
        }

        ReservationDto reservation;
        try
        {
            reservation = await reservationClient.CreateReservationAsync(Token,
                new CreateReservationDto(request.HotelUid, payment.PaymentUid, request.StartDate, request.EndDate));
        }
        catch (ServiceUnavailableException)
        {
            await CancelPaymentOrEnqueueAsync(payment.PaymentUid, Token);
            await DecrementLoyaltyOrEnqueueAsync(Token);
            throw;
        }

        return Ok(new CreateReservationResponse(
            reservation.ReservationUid,
            hotel.HotelUid,
            reservation.StartDate,
            reservation.EndDate,
            loyalty.Discount,
            reservation.Status,
            new PaymentInfo(payment.Status, payment.Price)));
    }

    [HttpDelete("reservations/{reservationUid:guid}")]
    public async Task<IActionResult> CancelReservation(Guid reservationUid)
    {
        var reservation = await reservationClient.GetReservationAsync(reservationUid, Token);
        if (reservation is null)
            return NotFound(new ErrorResponse("Reservation not found"));

        await reservationClient.CancelReservationAsync(reservationUid, Token);
        await CancelPaymentOrEnqueueAsync(reservation.PaymentUid, Token);

        await DecrementLoyaltyOrEnqueueAsync(Token);

        return NoContent();
    }

    [HttpGet("loyalty")]
    public async Task<ActionResult<LoyaltyInfoResponse>> GetLoyalty()
    {
        await retryQueue.ProcessAsync();
        return Ok(await loyaltyClient.GetAsync(Token));
    }

    private async Task<List<ReservationResponse>> GetUserReservationsAsync(string token)
    {
        var reservations = await reservationClient.GetReservationsAsync(token);
        var result = new List<ReservationResponse>();
        foreach (var reservation in reservations)
            result.Add(ToResponse(reservation, await GetPaymentOrFallbackAsync(reservation.PaymentUid, token)));
        return result;
    }

    private async Task<object> GetPaymentOrFallbackAsync(Guid paymentUid, string token)
    {
        try
        {
            var p = await paymentClient.GetAsync(paymentUid, token);
            return new PaymentInfo(p.Status, p.Price);
        }
        catch (ServiceUnavailableException)
        {
            return EmptyObject.Instance;
        }
    }

    private async Task<object> GetLoyaltyOrFallbackAsync(string token)
    {
        try
        {
            await retryQueue.ProcessAsync();
            return await loyaltyClient.GetAsync(token);
        }
        catch (ServiceUnavailableException)
        {
            return EmptyObject.Instance;
        }
    }

    private async Task CancelPaymentOrEnqueueAsync(Guid paymentUid, string token)
    {
        try
        {
            await paymentClient.CancelAsync(paymentUid, token);
            logger.LogInformation("Payment {PaymentUid} canceled", paymentUid);
        }
        catch (ServiceUnavailableException)
        {
            retryQueue.Enqueue($"cancel payment {paymentUid}",
                sp => sp.GetRequiredService<PaymentClient>().CancelAsync(paymentUid, token));
        }
    }

    private async Task DecrementLoyaltyOrEnqueueAsync(string token)
    {
        try
        {
            await loyaltyClient.DecrementAsync(token);
        }
        catch (ServiceUnavailableException)
        {
            retryQueue.Enqueue($"loyalty decrement for {User.Username()}",
                sp => sp.GetRequiredService<LoyaltyClient>().DecrementAsync(token));
        }
    }

    private static ReservationResponse ToResponse(ReservationDto r, object payment) => new(
        r.ReservationUid,
        new HotelInfo(
            r.Hotel.HotelUid,
            r.Hotel.Name,
            $"{r.Hotel.Country}, {r.Hotel.City}, {r.Hotel.Address}",
            r.Hotel.Stars),
        r.StartDate,
        r.EndDate,
        r.Status,
        payment);
}
