namespace BookingService.Application.Abstractions;

/// <summary>
/// Thrown by <see cref="IPurchaseSessionStore.SaveAsync"/> when the session changed since it was read: the
/// save lost a race with another writer of the same purchase session. It inherits
/// <see cref="InvalidOperationException"/>, so a use case that does not handle it still answers a 500.
/// </summary>
public sealed class PurchaseSessionConcurrencyException : InvalidOperationException
{
    public PurchaseSessionConcurrencyException(Guid purchaseId)
        : base($"Purchase session {purchaseId} was modified concurrently.")
    {
        PurchaseId = purchaseId;
    }

    public Guid PurchaseId { get; }
}
