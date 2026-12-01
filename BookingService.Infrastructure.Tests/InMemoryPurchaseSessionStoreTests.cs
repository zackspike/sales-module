using BookingService.Application.Abstractions;
using BookingService.Domain.Purchases;
using BookingService.Infrastructure.Caching;

namespace BookingService.Infrastructure.Tests;

public class InMemoryPurchaseSessionStoreTests
{
    private readonly ManualClock _clock = new();
    private readonly InMemoryPurchaseSessionStore _store;

    public InMemoryPurchaseSessionStoreTests()
    {
        _store = new InMemoryPurchaseSessionStore(_clock);
    }

    private PurchaseSession NewSession(TimeSpan duration) =>
        PurchaseSession.Start(
            Guid.NewGuid(),
            "Jane Doe",
            "jane.doe@example.com",
            _clock.GetUtcNow().UtcDateTime,
            duration);

    private static async Task<bool> TrySaveAsync(InMemoryPurchaseSessionStore store, PurchaseSession purchase)
    {
        try
        {
            await store.SaveAsync(purchase, CancellationToken.None);
            return true;
        }
        catch (PurchaseSessionConcurrencyException)
        {
            return false;
        }
    }

    [Fact]
    public async Task Session_round_trips_and_expires()
    {
        var purchase = NewSession(TimeSpan.FromMinutes(1));
        var seat = Guid.NewGuid();
        purchase.Hold(purchase.EventId, seat, 3, _clock.GetUtcNow().UtcDateTime);
        purchase.SetPaymentToken("pay_tok_test");

        await _store.SaveAsync(purchase, CancellationToken.None);

        var loaded = await _store.GetAsync(purchase.Id, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal(purchase.Id, loaded.Id);
        Assert.Equal(purchase.EventId, loaded.EventId);
        Assert.Equal(purchase.Name, loaded.Name);
        Assert.Equal(purchase.Email, loaded.Email);
        Assert.Equal(purchase.ExpiresAtUtc, loaded.ExpiresAtUtc);
        Assert.Equal([seat], loaded.HeldEventSeatIds);
        Assert.Equal("pay_tok_test", loaded.PaymentToken);

        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(await _store.GetAsync(purchase.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Concurrent_writes_to_one_session_conflict()
    {
        var purchase = NewSession(TimeSpan.FromMinutes(1));

        await _store.SaveAsync(purchase, CancellationToken.None);

        var first = await _store.GetAsync(purchase.Id, CancellationToken.None);
        var second = await _store.GetAsync(purchase.Id, CancellationToken.None);
        Assert.NotNull(first);
        Assert.NotNull(second);

        first.Hold(first.EventId, Guid.NewGuid(), 3, _clock.GetUtcNow().UtcDateTime);
        second.Hold(second.EventId, Guid.NewGuid(), 3, _clock.GetUtcNow().UtcDateTime);

        var results = await Task.WhenAll(
            TrySaveAsync(_store, first),
            TrySaveAsync(_store, second));

        Assert.Single(results, saved => saved);
        Assert.Single(results, saved => !saved);

        var stored = await _store.GetAsync(purchase.Id, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Single(stored.HeldEventSeatIds);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
