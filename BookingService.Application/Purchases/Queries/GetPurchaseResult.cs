using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Application.Purchases.Queries;

public enum GetPurchaseStatus
{
    /// <summary>The purchase session is alive (HTTP 200).</summary>
    Found,

    /// <summary>The purchase session is missing or expired (HTTP 401, SESSION_EXPIRED).</summary>
    SessionExpired
}

/// <summary>
/// Outcome of <see cref="GetPurchaseHandler"/>. <see cref="Purchase"/> is set only when the status is
/// <see cref="GetPurchaseStatus.Found"/>.
/// </summary>
public sealed record GetPurchaseResult(GetPurchaseStatus Status, PurchaseSummary? Purchase = null)
{
    public static GetPurchaseResult Of(GetPurchaseStatus status) => new(status);

    public static GetPurchaseResult Found(PurchaseSummary purchase) => new(GetPurchaseStatus.Found, purchase);
}
