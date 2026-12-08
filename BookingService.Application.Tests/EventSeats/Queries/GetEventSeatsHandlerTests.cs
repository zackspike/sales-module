using BookingService.Application.EventSeats.Queries;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Application.Tests.EventSeats.Queries;

public class GetEventSeatsHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string ZoneId = "zone_main";
    private const string VenueSeatA1 = "seat_A1";
    private const string VenueSeatA2 = "seat_A2";
    private const string VenueSeatA10 = "seat_A10";
    private const string VenueSeatB1 = "seat_B1";

    [Fact]
    public async Task Returns_all_seats_sorted_ordinal_ignore_case()
    {
        var seats = new[] { Seat("a-2"), SoldSeat("A-10"), Seat("B-1") };
        var repository = new FakeEventSeatRepository(seats);
        var result = await Handler(repository, VenueCatalog(seats)).HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(["A-10", "a-2", "B-1"], result.Select(seat => seat.SeatNumber));
    }

    [Fact]
    public async Task Stored_label_remains_the_external_seat_number_for_string_venue_ids()
    {
        var seat = EventSeat.CreateAvailable(EventId, "seat_A-1", "zone_main", "A-1 label", "A");
        var result = await Handler(
            new FakeEventSeatRepository(seat),
            new FakeVenueSeatCatalog()).HandleAsync(new(EventId), CancellationToken.None);

        var listed = Assert.Single(result!);
        Assert.Equal("A-1 label", listed.SeatNumber);
        Assert.Equal("A", listed.Row);
    }

    [Fact]
    public async Task Row_and_zone_come_from_the_stored_seat_and_the_event_zone()
    {
        var seat = EventSeat.CreateAvailable(EventId, VenueSeatA1, ZoneId, "12", "A");

        var result = await Handler(
            new FakeEventSeatRepository(seat),
            new FakeVenueSeatCatalog()).HandleAsync(new(EventId), CancellationToken.None);

        var listed = Assert.Single(result!);
        Assert.Equal("12", listed.SeatNumber);
        Assert.Equal("A", listed.Row);
        Assert.Equal(ZoneId, listed.ZoneId);
        Assert.Equal("General", listed.ZoneName);
        Assert.Equal(50_000, listed.Price);
    }

    [Fact]
    public async Task Row_is_null_for_a_seat_outside_a_row()
    {
        var seat = EventSeat.CreateAvailable(EventId, VenueSeatA1, ZoneId, "12", row: null);

        var result = await Handler(
            new FakeEventSeatRepository(seat),
            new FakeVenueSeatCatalog()).HandleAsync(new(EventId), CancellationToken.None);

        var listed = Assert.Single(result!);
        Assert.Equal("12", listed.SeatNumber);
        Assert.Null(listed.Row);
    }

    [Fact]
    public async Task Seat_without_a_matching_event_zone_has_no_zone_name_or_price()
    {
        var seat = Seat("A-1");
        var catalog = new FakeEventCatalog(EventId).With(
            FakeEventCatalog.OnSale(EventId, DateTime.UtcNow) with
            {
                Zones = [new EventZone("another-zone", "Other", 99_900)]
            });

        var result = await Handler(
            new FakeEventSeatRepository(seat),
            VenueCatalog(seat),
            catalog: catalog).HandleAsync(new(EventId), CancellationToken.None);

        var listed = Assert.Single(result!);
        Assert.Equal(ZoneId, listed.ZoneId);
        Assert.Null(listed.ZoneName);
        Assert.Null(listed.Price);
    }

    [Fact]
    public async Task Each_seat_has_its_status()
    {
        var free = Seat("A-1");
        var locked = Seat("A-2");
        var sold = SoldSeat("B-1");
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(locked.Id, "buyer@example.com", TimeSpan.FromMinutes(10));
        locks.TryAcquire(sold.Id, "stale@example.com", TimeSpan.FromMinutes(10));

        var result = await Handler(new FakeEventSeatRepository(free, locked, sold), VenueCatalog(free, locked, sold), locks: locks)
            .HandleAsync(new(EventId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(
            [
                new EventSeatAvailability(free.Id, "A-1", EventSeatAvailabilityStatus.Available, "row-a", ZoneId, "General", 50_000),
                new EventSeatAvailability(locked.Id, "a-2", EventSeatAvailabilityStatus.Reserved, "row-a", ZoneId, "General", 50_000),
                new EventSeatAvailability(sold.Id, "B-1", EventSeatAvailabilityStatus.Sold, "row-a", ZoneId, "General", 50_000)
            ],
            result);
    }

    [Fact]
    public async Task Cache_hit_skips_event_and_repository_but_still_applies_locks()
    {
        var seat = Seat("A-1");
        var cache = new FakeEventSeatsCache();
        cache.Values[EventId] =
            [new EventSeatAvailability(seat.Id, "A-1", EventSeatAvailabilityStatus.Available, "row-a", ZoneId, "General", 50_000)];
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(seat.Id, "buyer", TimeSpan.FromMinutes(10));
        var repository = new FakeEventSeatRepository(seat);
        var catalog = new FakeEventCatalog();

        var result = await Handler(repository, VenueCatalog(seat), cache, locks, catalog).HandleAsync(new(EventId), CancellationToken.None);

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

        var result = await Handler(repository, VenueCatalog(seat), cache, locks).HandleAsync(new(EventId), CancellationToken.None);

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
        var handler = Handler(repository, VenueCatalog(seat), cache);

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
            new FakeVenueSeatCatalog(),
            cache,
            new FakeEventSeatLockStore(),
            catalog)
            .HandleAsync(new(EventId), CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(cache.Values);
        Assert.Contains(EventId, catalog.RequestedIds);
    }

    [Fact]
    public async Task Missing_venue_seat_throws_without_setting_cache()
    {
        var seat = Seat("A-1");
        var cache = new FakeEventSeatsCache();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Handler(
            new FakeEventSeatRepository(seat),
            new FakeVenueSeatCatalog(),
            cache,
            new FakeEventSeatLockStore()).HandleAsync(new(EventId), CancellationToken.None));
        Assert.Equal(0, cache.SetCalls);
    }

    private static EventSeat Seat(string number) => EventSeat.CreateAvailable(
        EventId,
        number switch
        {
            "a-2" or "A-2" => VenueSeatA2,
            "A-10" => VenueSeatA10,
            "B-1" => VenueSeatB1,
            _ => VenueSeatA1
        },
        ZoneId);

    private static EventSeat SoldSeat(string number)
    {
        var seat = Seat(number);
        seat.Sell(TestPurchases.Holding(seat), DateTime.UtcNow);
        return seat;
    }

    private static FakeVenueSeatCatalog VenueCatalog(params EventSeat[] seats) =>
        new(seats.Select(seat => new VenueSeat(seat.VenueSeatId, ZoneId, SeatNumber(seat), "row-a")).ToArray());

    private static string SeatNumber(EventSeat seat) => seat.VenueSeatId switch
    {
        var id when id == VenueSeatA2 => "a-2",
        var id when id == VenueSeatA10 => "A-10",
        var id when id == VenueSeatB1 => "B-1",
        _ => "A-1"
    };

    private static GetEventSeatsHandler Handler(
        FakeEventSeatRepository repository,
        FakeVenueSeatCatalog venue,
        FakeEventSeatsCache? cache = null,
        FakeEventSeatLockStore? locks = null,
        FakeEventCatalog? catalog = null) =>
        new(
            repository,
            catalog ?? new FakeEventCatalog(EventId),
            cache ?? new FakeEventSeatsCache(),
            locks ?? new FakeEventSeatLockStore(),
            venue);
}
