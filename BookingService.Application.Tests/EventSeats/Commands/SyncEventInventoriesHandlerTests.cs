using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.Commands;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Application.Tests.EventSeats.Commands;

public class SyncEventInventoriesHandlerTests
{
    private static readonly Guid VenueId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly VenueSeat[] Map =
    [
        new("s-1", "floor", "1", "A"),
        new("s-2", "floor", "2", "A"),
        new("s-x", "unpriced", "X", null)
    ];

    [Fact]
    public async Task Builds_the_inventory_of_an_event_without_one_from_its_pinned_map()
    {
        var @event = Event(salesStartAtUtc: DateTime.UtcNow.AddDays(-1));
        var store = new FakeInventoryStore(new PendingEventInventory(@event, HasInventory: false));
        var map = new FakeVenueSeatMap { [(VenueId, 3)] = Map };
        var cache = new FakeEventSeatsCache();

        var built = await Handler(store, map, cache).HandleAsync(CancellationToken.None);

        Assert.Equal(1, built);
        Assert.Equal([(VenueId, 3)], map.Requests);
        var (replaced, seats) = Assert.Single(store.Replaced);
        Assert.Same(@event, replaced);
        Assert.Equal(["s-1", "s-2"], seats.Select(seat => seat.VenueSeatId));
        Assert.Equal(1, cache.InvalidateCalls);
    }

    [Fact]
    public async Task Rebuilds_an_inventory_from_another_map_while_sales_are_not_open()
    {
        var @event = Event(salesStartAtUtc: DateTime.UtcNow.AddDays(1));
        var store = new FakeInventoryStore(new PendingEventInventory(@event, HasInventory: true));

        var built = await Handler(store, new FakeVenueSeatMap { [(VenueId, 3)] = Map }).HandleAsync(CancellationToken.None);

        Assert.Equal(1, built);
        Assert.Single(store.Replaced);
    }

    [Fact]
    public async Task Keeps_an_inventory_from_another_map_once_sales_opened()
    {
        var @event = Event(salesStartAtUtc: DateTime.UtcNow.AddMinutes(-1));
        var store = new FakeInventoryStore(new PendingEventInventory(@event, HasInventory: true));
        var map = new FakeVenueSeatMap { [(VenueId, 3)] = Map };

        var built = await Handler(store, map).HandleAsync(CancellationToken.None);

        Assert.Equal(0, built);
        Assert.Empty(map.Requests);
        Assert.Empty(store.Replaced);
    }

    [Fact]
    public async Task An_unknown_map_version_is_skipped_and_the_next_event_is_still_built()
    {
        var unknown = Event(mapVersion: 9);
        var known = Event();
        var store = new FakeInventoryStore(
            new PendingEventInventory(unknown, HasInventory: false),
            new PendingEventInventory(known, HasInventory: false));

        var built = await Handler(store, new FakeVenueSeatMap { [(VenueId, 3)] = Map }).HandleAsync(CancellationToken.None);

        Assert.Equal(1, built);
        Assert.Equal([known.Id], store.Replaced.Select(r => r.Event.Id));
    }

    [Fact]
    public async Task An_inventory_with_a_sold_seat_is_not_counted_nor_uncached()
    {
        var store = new FakeInventoryStore(new PendingEventInventory(Event(), HasInventory: true)) { RefuseReplace = true };
        var cache = new FakeEventSeatsCache();

        var built = await Handler(store, new FakeVenueSeatMap { [(VenueId, 3)] = Map }, cache)
            .HandleAsync(CancellationToken.None);

        Assert.Equal(0, built);
        Assert.Equal(0, cache.InvalidateCalls);
    }

    private static Event Event(int mapVersion = 3, DateTime? salesStartAtUtc = null) => new(
        Guid.NewGuid(),
        1,
        "Rock Fest",
        "The Rockers",
        VenueId,
        mapVersion,
        DateTime.UtcNow.AddDays(30),
        salesStartAtUtc ?? DateTime.UtcNow.AddDays(1),
        DateTime.UtcNow.AddDays(29),
        [new EventZone("floor", "Floor", 65_000)]);

    private static SyncEventInventoriesHandler Handler(
        FakeInventoryStore store,
        FakeVenueSeatMap map,
        FakeEventSeatsCache? cache = null) =>
        new(store, map, cache ?? new FakeEventSeatsCache(), NullLogger<SyncEventInventoriesHandler>.Instance);

    private sealed class FakeInventoryStore(params PendingEventInventory[] pending) : IEventInventoryStore
    {
        public bool RefuseReplace { get; init; }

        public List<(Event Event, IReadOnlyList<EventSeat> Seats)> Replaced { get; } = [];

        public Task<IReadOnlyList<PendingEventInventory>> GetPendingAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PendingEventInventory>>(pending);

        public Task<bool> ReplaceAsync(Event @event, IReadOnlyList<EventSeat> seats, CancellationToken cancellationToken)
        {
            if (RefuseReplace)
            {
                return Task.FromResult(false);
            }

            Replaced.Add((@event, seats));
            return Task.FromResult(true);
        }
    }

    private sealed class FakeVenueSeatMap : Dictionary<(Guid VenueId, int Version), IReadOnlyList<VenueSeat>>, IVenueSeatMap
    {
        public List<(Guid, int)> Requests { get; } = [];

        public Task<IReadOnlyList<VenueSeat>?> GetSeatsAsync(Guid venueId, int mapVersion, CancellationToken cancellationToken)
        {
            Requests.Add((venueId, mapVersion));
            return Task.FromResult(this.GetValueOrDefault((venueId, mapVersion)));
        }
    }
}
