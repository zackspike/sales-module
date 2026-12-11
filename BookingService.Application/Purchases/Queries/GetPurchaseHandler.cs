using BookingService.Application.Abstractions;
using BookingService.Application.Purchases.Commands;
using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Application.Purchases.Queries;

/// <summary>
/// Returns the caller's live purchase session, so the front can resume it after a reload instead of starting
/// another purchase while the seats of this one stay held. A missing or expired session is SessionExpired (401);
/// an expired one first frees its seats, as every use case does. It only reads the session: it never saves it,
/// and calls neither Payment nor PostgreSQL.
/// </summary>
public sealed class GetPurchaseHandler
{
    private readonly IPurchaseSessionStore _sessions;
    private readonly IEventSeatLockStore _eventSeatLocks;

    public GetPurchaseHandler(IPurchaseSessionStore sessions, IEventSeatLockStore eventSeatLocks)
    {
        _sessions = sessions;
        _eventSeatLocks = eventSeatLocks;
    }

    public async Task<GetPurchaseResult> HandleAsync(GetPurchaseQuery query, CancellationToken cancellationToken)
    {
        using var activity = BookingTelemetry.StartUseCase("GetPurchase");
        var result = await HandleCoreAsync(query, cancellationToken);
        BookingTelemetry.Record(activity, BookingTelemetry.PurchaseReads, result.Status);
        return result;
    }

    private async Task<GetPurchaseResult> HandleCoreAsync(GetPurchaseQuery query, CancellationToken cancellationToken)
    {
        var purchase = await _sessions.GetAsync(query.PurchaseId, cancellationToken);
        if (purchase is null)
        {
            return GetPurchaseResult.Of(GetPurchaseStatus.SessionExpired);
        }

        if (purchase.IsExpired(DateTime.UtcNow))
        {
            await PurchaseSessionExpiration.ReleaseHeldSeatsAsync(purchase, _eventSeatLocks, cancellationToken);
            return GetPurchaseResult.Of(GetPurchaseStatus.SessionExpired);
        }

        return GetPurchaseResult.Found(new PurchaseSummary(
            purchase.Id,
            purchase.EventId,
            purchase.ExpiresAtUtc,
            purchase.HeldEventSeatIds.ToArray()));
    }
}
