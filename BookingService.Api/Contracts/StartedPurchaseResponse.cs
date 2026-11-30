using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Contracts;

/// <summary>
/// Response of POST /purchase. The purchase cookie is set alongside it.
/// </summary>
/// <param name="PurchaseId">Identifier of the purchase session.</param>
/// <param name="ExpiresAt">UTC time when the session ends. Held seats expire at the same time.</param>
public sealed record StartedPurchaseResponse(Guid PurchaseId, DateTime ExpiresAt)
{
    public static StartedPurchaseResponse From(StartedPurchase purchase) => new(
        purchase.PurchaseId,
        purchase.ExpiresAtUtc);
}
