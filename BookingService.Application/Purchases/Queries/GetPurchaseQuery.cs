namespace BookingService.Application.Purchases.Queries;

/// <summary>
/// Input of GET /purchase. The purchase comes from the purchase cookie, so the request carries nothing else.
/// </summary>
public sealed record GetPurchaseQuery(Guid PurchaseId);
