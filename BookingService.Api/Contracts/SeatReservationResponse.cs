using System.Text.Json.Serialization;
using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Contracts;

/// <summary>
/// Seat held for a purchase until <see cref="ExpiresAtUtc"/>.
/// </summary>
/// <param name="SeatNumber">Designated seat number (e.g., 'A-1').</param>
/// <param name="Row">Row label of the seat (e.g., 'A'); null for a seat outside a row.</param>
/// <param name="ExpiresAtUtc">UTC time when the purchase session ends and the hold expires.</param>
public sealed record SeatReservationResponse(
    string SeatNumber,
    string? Row,
    [property: JsonPropertyName("expiresAt")]
    DateTime ExpiresAtUtc)
{
    public static SeatReservationResponse From(HeldEventSeat seat) => new(
        seat.SeatNumber,
        seat.Row,
        seat.ExpiresAtUtc);
}
