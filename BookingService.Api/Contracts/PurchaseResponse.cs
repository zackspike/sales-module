using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Contracts;

/// <summary>
/// Response of GET /purchase: the caller's live purchase, to resume it after a reload. It carries neither the
/// buyer's name and email nor the payment token; the front gets the token again from POST /startpayment.
/// </summary>
/// <param name="PurchaseId">Identifier of the purchase session.</param>
/// <param name="EventId">The event the purchase was opened for.</param>
/// <param name="ExpiresAt">UTC time when the session ends. Held seats expire at the same time.</param>
/// <param name="HeldSeatIds">
/// Event seat ids the purchase holds: the same ticketId that reserve and release take in the route.
/// </param>
public sealed record PurchaseResponse(Guid PurchaseId, Guid EventId, DateTime ExpiresAt, IReadOnlyList<Guid> HeldSeatIds)
{
    public static PurchaseResponse From(PurchaseSummary purchase) => new(
        purchase.PurchaseId,
        purchase.EventId,
        purchase.ExpiresAtUtc,
        purchase.HeldEventSeatIds);
}
