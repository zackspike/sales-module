using BookingService.Application.EventSeats.Commands;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Application.Tests.EventSeats.Commands;

public class BuildEventInventoryHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid VenueId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string ZoneA = "zone-a";
    private const string ZoneB = "zone-b";

    [Fact]
    public async Task Builds_seats_from_the_pinned_map_only_for_priced_zones()
    {
        var @event = Event(version: 4, salesStartAtUtc: DateTime.UtcNow.AddDays(1), new EventZone(ZoneA, "A", 100));
        var map = Map(4,
            new("seat-a-1", ZoneA, "1", "A"),
            new("seat-b-1", ZoneB, "1", "B"),
            new("unpriced", "zone-c", "1", "C"),
            new("unassigned", null, "1", "D"));
        var context = new Context(@event, map);

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.Built, status);
        Assert.Collection(
            context.Repository.Seats,
            seat =>
            {
                Assert.Equal("seat-a-1", seat.VenueSeatId);
                Assert.Equal(ZoneA, seat.ZoneId);
                Assert.Equal("1", seat.Label);
                Assert.Equal("A", seat.Row);
            });
        Assert.Equal(new EventInventorySnapshot(EventId, VenueId, 4, ZoneA), await context.Repository.GetInventorySnapshotAsync(EventId, CancellationToken.None));
        Assert.Equal(1, context.Cache.InvalidateCalls);
        Assert.Equal([(VenueId, 4)], context.VenueMaps.RequestedMaps);
    }

    [Fact]
    public async Task Rebuilds_when_the_priced_zones_change_with_the_same_map_version()
    {
        var @event = Event(version: 4, salesStartAtUtc: DateTime.UtcNow.AddDays(1),
            new EventZone(ZoneA, "A", 100), new EventZone(ZoneB, "B", 200));
        var oldSeat = EventSeat.CreateAvailable(EventId, "seat-a-1", ZoneA, "1");
        var context = new Context(@event, Map(4, new("seat-a-1", ZoneA, "1", "A"), new("seat-b-1", ZoneB, "1", "B")), oldSeat);
        context.Repository.SetInventorySnapshot(new(EventId, VenueId, 4, ZoneA));

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.Built, status);
        Assert.Equal(["seat-a-1", "seat-b-1"], context.Repository.Seats.Select(seat => seat.VenueSeatId));
    }

    [Fact]
    public async Task First_build_after_sales_start_keeps_existing_seats_fans_may_hold()
    {
        var @event = Event(version: 4, salesStartAtUtc: DateTime.UtcNow.AddSeconds(-1), new EventZone(ZoneA, "A", 100));
        var legacySeat = EventSeat.CreateAvailable(EventId, "legacy-seat", ZoneA, "1");
        var context = new Context(@event, Map(4, new VenueSeat("seat-a-1", ZoneA, "1", "A")), legacySeat);

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.RebuildNotAllowed, status);
        Assert.Equal("legacy-seat", Assert.Single(context.Repository.Seats).VenueSeatId);
        Assert.Empty(context.VenueMaps.RequestedMaps);
    }

    [Fact]
    public async Task First_build_after_sales_start_fills_an_event_without_seats()
    {
        var @event = Event(version: 4, salesStartAtUtc: DateTime.UtcNow.AddSeconds(-1), new EventZone(ZoneA, "A", 100));
        var context = new Context(@event, Map(4, new VenueSeat("seat-a-1", ZoneA, "1", "A")));

        Assert.Equal(BuildEventInventoryStatus.Built, await context.Handler.HandleAsync(EventId, CancellationToken.None));
        Assert.Equal("seat-a-1", Assert.Single(context.Repository.Seats).VenueSeatId);
    }

    [Fact]
    public async Task Rebuilds_changed_map_version_before_sales_and_replaces_the_snapshot()
    {
        var @event = Event(version: 5, salesStartAtUtc: DateTime.UtcNow.AddDays(1), new EventZone(ZoneA, "A", 100));
        var oldSeat = EventSeat.CreateAvailable(EventId, "old-seat", ZoneA, "A-1");
        var context = new Context(@event, Map(5, new VenueSeat("new-seat", ZoneA, "2", "A")), oldSeat);
        context.Repository.SetInventorySnapshot(new(EventId, VenueId, 4, ZoneA));

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.Built, status);
        Assert.Equal("new-seat", Assert.Single(context.Repository.Seats).VenueSeatId);
        Assert.Equal(new EventInventorySnapshot(EventId, VenueId, 5, ZoneA), await context.Repository.GetInventorySnapshotAsync(EventId, CancellationToken.None));
        Assert.Equal(1, context.Cache.InvalidateCalls);
    }

    [Fact]
    public async Task Does_not_rebuild_after_sales_start()
    {
        var @event = Event(version: 5, salesStartAtUtc: DateTime.UtcNow.AddSeconds(-1), new EventZone(ZoneA, "A", 100));
        var oldSeat = EventSeat.CreateAvailable(EventId, "old-seat", ZoneA, "A-1");
        var context = new Context(@event, Map(5, new VenueSeat("new-seat", ZoneA, "2", "A")), oldSeat);
        context.Repository.SetInventorySnapshot(new(EventId, VenueId, 4, ZoneA));

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.RebuildNotAllowed, status);
        Assert.Equal("old-seat", Assert.Single(context.Repository.Seats).VenueSeatId);
        Assert.Empty(context.VenueMaps.RequestedMaps);
        Assert.Equal(0, context.Cache.InvalidateCalls);
    }

    [Fact]
    public async Task Missing_map_keeps_existing_inventory_for_a_later_retry()
    {
        var @event = Event(version: 4, salesStartAtUtc: DateTime.UtcNow.AddDays(1), new EventZone(ZoneA, "A", 100));
        var oldSeat = EventSeat.CreateAvailable(EventId, "manual-seat", ZoneA, "A-1");
        var context = new Context(@event, null, oldSeat);

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.MapUnavailable, status);
        Assert.Equal("manual-seat", Assert.Single(context.Repository.Seats).VenueSeatId);
        Assert.Null(await context.Repository.GetInventorySnapshotAsync(EventId, CancellationToken.None));
        Assert.Equal(0, context.Cache.InvalidateCalls);
    }

    [Fact]
    public async Task Existing_snapshot_is_idempotent_and_does_not_read_the_map_again()
    {
        var @event = Event(version: 4, salesStartAtUtc: DateTime.UtcNow.AddDays(-1), new EventZone(ZoneA, "A", 100));
        var seat = EventSeat.CreateAvailable(EventId, "seat-a-1", ZoneA, "A-1");
        var context = new Context(@event, map: null, seat);
        context.Repository.SetInventorySnapshot(new(EventId, VenueId, 4, ZoneA));

        var status = await context.Handler.HandleAsync(EventId, CancellationToken.None);

        Assert.Equal(BuildEventInventoryStatus.Unchanged, status);
        Assert.Empty(context.VenueMaps.RequestedMaps);
        Assert.Equal(0, context.Cache.InvalidateCalls);
    }

    private static Event Event(int version, DateTime salesStartAtUtc, params EventZone[] zones) =>
        new(EventId, 1, "Event", "Artist", VenueId, version, DateTime.UtcNow.AddDays(30),
            salesStartAtUtc, DateTime.UtcNow.AddDays(31), zones);

    private static VenueMap Map(int version, params VenueSeat[] seats) =>
        new(VenueId.ToString(), version, [ZoneA, ZoneB], seats);

    private sealed class Context
    {
        public Context(Event @event, VenueMap? map, params EventSeat[] existingSeats)
        {
            Events = new FakeEventCatalog([@event]);
            Repository = new FakeEventSeatRepository(existingSeats);
            VenueMaps = new FakeVenueMapSource();
            if (map is not null)
            {
                VenueMaps.Add(VenueId, map);
            }
        }

        public FakeEventCatalog Events { get; }
        public FakeEventSeatRepository Repository { get; }
        public FakeVenueMapSource VenueMaps { get; }
        public FakeEventSeatsCache Cache { get; } = new();

        public BuildEventInventoryHandler Handler => new(
            Events,
            Repository,
            VenueMaps,
            Cache,
            NullLogger<BuildEventInventoryHandler>.Instance);
    }
}
