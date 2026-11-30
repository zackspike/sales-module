using System.Runtime.CompilerServices;
using BookingService.Domain.Purchases;

namespace BookingService.Infrastructure.Caching;

/// <summary>
/// Remembers the exact stored value each <see cref="PurchaseSession"/> instance was read from, so a
/// later save can detect that another writer changed it in the meantime.
/// </summary>
internal sealed class PurchaseSessionSnapshotRegistry
{
    private readonly ConditionalWeakTable<PurchaseSession, byte[]> _expectedValues = new();

    public byte[]? ExpectedValueOf(PurchaseSession purchase) =>
        _expectedValues.TryGetValue(purchase, out var value) ? value : null;

    public void Remember(PurchaseSession purchase, byte[] value) =>
        _expectedValues.AddOrUpdate(purchase, value);
}
