namespace BookingService.Application.Purchases.ReadModels;

/// <summary>
/// A live purchase session, so the front can resume it after a reload. It carries neither the buyer's name
/// and email nor the payment token: the front gets the token again from the idempotent start payment.
/// </summary>
/// <param name="PurchaseId">Identifier of the purchase; it travels in the purchase cookie.</param>
/// <param name="EventId">The event the purchase was opened for.</param>
/// <param name="ExpiresAtUtc">UTC time when the session and every seat it holds expire.</param>
/// <param name="HeldEventSeatIds">The event seats the purchase holds.</param>
public sealed record PurchaseSummary(
    Guid PurchaseId,
    Guid EventId,
    DateTime ExpiresAtUtc,
    IReadOnlyList<Guid> HeldEventSeatIds);
