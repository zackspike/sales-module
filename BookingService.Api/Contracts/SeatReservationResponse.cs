using System.Text.Json.Serialization;
using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Contracts;

/// <summary>
/// Seat held for a purchase until <see cref="ExpiresAtUtc"/>.
/// </summary>
/// <param name="SeatNumber">Designated seat number (e.g., 'A-1').</param>
/// <param name="ExpiresAtUtc">UTC time when the purchase session ends and the hold expires.</param>
public sealed record SeatReservationResponse(
    string SeatNumber,
    [property: JsonPropertyName("expiresAt")]
    DateTime ExpiresAtUtc)
{
    public static SeatReservationResponse From(HeldEventSeat seat) => new(
        seat.SeatNumber,
        seat.ExpiresAtUtc);
}
