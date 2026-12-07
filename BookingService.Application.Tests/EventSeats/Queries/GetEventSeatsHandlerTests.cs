using BookingService.Application.EventSeats.Queries;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Application.Tests.EventSeats.Queries;

public class GetEventSeatsHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string ZoneId = "floor";

    [Fact]
    public async Task Returns_all_seats_sorted_ordinal_ignore_case()
    {
        var seats = new[] { Seat("a-2"), SoldSeat("A-10"), Seat("B-1") };
        var repository = new FakeEventSeatRepository(seats);
        var result = await Handler(repository).HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(["A-10", "a-2", "B-1"], result.Select(seat => seat.SeatNumber));
    }

    [Fact]
    public async Task Each_seat_has_its_status()
    {
        var free = Seat("A-1");
        var locked = Seat("a-2");
        var sold = SoldSeat("B-1");
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(locked.Id, "buyer@example.com", TimeSpan.FromMinutes(10));
        locks.TryAcquire(sold.Id, "stale@example.com", TimeSpan.FromMinutes(10));

        var result = await Handler(new FakeEventSeatRepository(free, locked, sold), locks: locks)
            .HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(
            [
                new EventSeatAvailability(free.Id, "A-1", EventSeatAvailabilityStatus.Available, null, ZoneId, "Floor", 65_000),
                new EventSeatAvailability(locked.Id, "a-2", EventSeatAvailabilityStatus.Reserved, null, ZoneId, "Floor", 65_000),
                new EventSeatAvailability(sold.Id, "B-1", EventSeatAvailabilityStatus.Sold, null, ZoneId, "Floor", 65_000)
            ],
            result);
    }

    [Fact]
    public async Task Cache_hit_skips_event_and_repository_but_still_applies_locks()
    {
        var seat = Seat("A-1");
        var cache = new FakeEventSeatsCache();
        cache.Values[EventId] = [EventSeatAvailability.Of(seat, FakeEventCatalog.EventOf(EventId), EventSeatAvailabilityStatus.Available)];
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(seat.Id, "buyer", TimeSpan.FromMinutes(10));
        var repository = new FakeEventSeatRepository(seat);
        var catalog = new FakeEventCatalog();

        var result = await Handler(repository, cache, locks, catalog).HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(EventSeatAvailabilityStatus.Reserved, Assert.Single(result).Status);
        Assert.Equal(0, repository.GetByEventCalls);
        Assert.Empty(catalog.RequestedIds);
        Assert.Equal(0, cache.SetCalls);
    }

    [Fact]
    public async Task Cache_miss_caches_stored_status_without_locks()
    {
        var seat = Seat("A-1");
        var repository = new FakeEventSeatRepository(seat);
        var cache = new FakeEventSeatsCache();
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(seat.Id, "buyer@example.com", TimeSpan.FromMinutes(10));

        var result = await Handler(repository, cache, locks).HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(EventSeatAvailabilityStatus.Reserved, Assert.Single(result).Status);
        Assert.Equal(EventSeatAvailabilityStatus.Available, Assert.Single(cache.Values[EventId]).Status);
        Assert.Equal(1, cache.SetCalls);
    }

    [Fact]
    public async Task Cached_seats_are_returned_after_repository_seat_is_sold()
    {
        var seat = Seat("A-1");
        var repository = new FakeEventSeatRepository(seat);
        var cache = new FakeEventSeatsCache();
        var handler = Handler(repository, cache);

        await handler.HandleAsync(new(EventId), CancellationToken.None);
        seat.Sell(TestPurchases.Holding(seat), DateTime.UtcNow);
        var second = await handler.HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(second);
        Assert.Equal(EventSeatAvailabilityStatus.Available, Assert.Single(second).Status);
        Assert.Equal(1, repository.GetByEventCalls);
    }

    [Fact]
    public async Task Unknown_event_returns_null_without_caching()
    {
        var cache = new FakeEventSeatsCache();
        var catalog = new FakeEventCatalog();
        var result = await Handler(
            new FakeEventSeatRepository(),
            cache,
            new FakeEventSeatLockStore(),
            catalog)
            .HandleAsync(new(EventId), CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(cache.Values);
        Assert.Contains(EventId, catalog.RequestedIds);
    }


    private static EventSeat Seat(string label) => EventSeat.CreateAvailable(EventId, $"s-{label}", ZoneId, label, null);

    private static EventSeat SoldSeat(string number)
    {
        var seat = Seat(number);
        seat.Sell(TestPurchases.Holding(seat), DateTime.UtcNow);
        return seat;
    }


    private static GetEventSeatsHandler Handler(
        FakeEventSeatRepository repository,
        FakeEventSeatsCache? cache = null,
        FakeEventSeatLockStore? locks = null,
        FakeEventCatalog? catalog = null) =>
        new(
            repository,
            catalog ?? new FakeEventCatalog(EventId),
            cache ?? new FakeEventSeatsCache(),
            locks ?? new FakeEventSeatLockStore());
}
