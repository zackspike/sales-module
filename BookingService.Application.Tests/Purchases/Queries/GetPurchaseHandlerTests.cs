using BookingService.Application.Purchases.Queries;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Application.Tests.Purchases.Fakes;
using BookingService.Domain.Purchases;

namespace BookingService.Application.Tests.Purchases.Queries;

public class GetPurchaseHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly TimeSpan SessionDuration = TimeSpan.FromMinutes(10);

    [Fact]
    public async Task Unknown_session_is_expired()
    {
        var result = await new GetPurchaseHandler(new FakePurchaseSessionStore(), new FakeEventSeatLockStore())
            .HandleAsync(new GetPurchaseQuery(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(GetPurchaseStatus.SessionExpired, result.Status);
        Assert.Null(result.Purchase);
    }

    [Fact]
    public async Task Expired_session_is_expired_and_frees_its_seats()
    {
        var eventSeatId = Guid.NewGuid();
        var session = ExpiredSession(eventSeatId);
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(eventSeatId, session.Id.ToString(), SessionDuration);

        var result = await new GetPurchaseHandler(new FakePurchaseSessionStore(session), locks)
            .HandleAsync(new GetPurchaseQuery(session.Id), CancellationToken.None);

        Assert.Equal(GetPurchaseStatus.SessionExpired, result.Status);
        Assert.Null(result.Purchase);
        Assert.Null(locks.GetHolderIdentifier(eventSeatId));
    }

    [Fact]
    public async Task Live_session_is_found_with_its_event_deadline_and_held_seats_and_is_not_saved()
    {
        var firstSeatId = Guid.NewGuid();
        var secondSeatId = Guid.NewGuid();
        var session = Session(firstSeatId, secondSeatId);
        var sessions = new FakePurchaseSessionStore(session);
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(firstSeatId, session.Id.ToString(), SessionDuration);
        locks.TryAcquire(secondSeatId, session.Id.ToString(), SessionDuration);

        var result = await new GetPurchaseHandler(sessions, locks)
            .HandleAsync(new GetPurchaseQuery(session.Id), CancellationToken.None);

        Assert.Equal(GetPurchaseStatus.Found, result.Status);
        Assert.NotNull(result.Purchase);
        Assert.Equal(session.Id, result.Purchase.PurchaseId);
        Assert.Equal(EventId, result.Purchase.EventId);
        Assert.Equal(session.ExpiresAtUtc, result.Purchase.ExpiresAtUtc);
        Assert.Equal([firstSeatId, secondSeatId], result.Purchase.HeldEventSeatIds);
        Assert.Equal(0, sessions.SaveCalls);
        Assert.Equal(session.Id.ToString(), locks.GetHolderIdentifier(firstSeatId));
        Assert.Equal(session.Id.ToString(), locks.GetHolderIdentifier(secondSeatId));
    }

    private static PurchaseSession Session(params Guid[] heldEventSeatIds)
    {
        var nowUtc = DateTime.UtcNow;
        var session = PurchaseSession.Start(EventId, "Juan Perez", "juan.perez@example.com", nowUtc, SessionDuration);
        foreach (var eventSeatId in heldEventSeatIds)
        {
            session.Hold(EventId, eventSeatId, heldEventSeatIds.Length, nowUtc);
        }

        return session;
    }

    private static PurchaseSession ExpiredSession(Guid heldEventSeatId)
    {
        var startedAtUtc = DateTime.UtcNow - SessionDuration - TimeSpan.FromMinutes(1);
        var session = PurchaseSession.Start(EventId, "Juan Perez", "juan.perez@example.com", startedAtUtc, SessionDuration);
        session.Hold(EventId, heldEventSeatId, 3, startedAtUtc);
        return session;
    }
}
