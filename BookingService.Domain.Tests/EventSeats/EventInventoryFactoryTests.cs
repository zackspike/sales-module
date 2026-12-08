using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Domain.Tests.EventSeats;

public class EventInventoryFactoryTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid VenueId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTime SalesStart = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Generates_available_seats_only_for_known_priced_zones()
    {
        const string zoneA = "zone-a";
        const string zoneB = "zone_b";
        var @event = EventOf([
            new EventZone(zoneA, "A", 10),
            new EventZone("zone-unknown", "Unknown", 20)
        ]);
        var map = new VenueMap(
            VenueId.ToString(),
            3,
            [zoneA, zoneB],
            [
                new VenueSeat("seat-a", zoneA, "1", "A"),
                new VenueSeat("seat-no-row", zoneA, "General", null),
                new VenueSeat("seat-b", zoneB, "B-1", "B"),
                new VenueSeat("seat-null", null, "C-1", "C"),
                new VenueSeat("seat-unknown", "zone-unknown", "D-1", "D")
            ]);

        var seats = EventInventoryFactory.GenerateEventSeats(@event, map);

        Assert.Collection(
            seats,
            seat =>
            {
                Assert.Equal(EventId, seat.EventId);
                Assert.Equal("seat-a", seat.VenueSeatId);
                Assert.Equal(zoneA, seat.ZoneId);
                Assert.Equal("1", seat.Label);
                Assert.Equal("1", seat.Label);
                Assert.Equal("A", seat.Row);
                Assert.Equal(EventSeatStatus.Available, seat.Status);
            },
            seat =>
            {
                Assert.Equal("seat-no-row", seat.VenueSeatId);
                Assert.Equal(zoneA, seat.ZoneId);
                Assert.Equal("General", seat.Label);
                Assert.Equal("General", seat.Label);
                Assert.Null(seat.Row);
            });
    }

    [Fact]
    public void Rejects_a_map_for_another_venue_or_version()
    {
        var @event = EventOf([]);
        var wrongVenue = new VenueMap(Guid.NewGuid().ToString(), 3, [], []);
        var wrongVersion = new VenueMap(VenueId.ToString(), 4, [], []);

        Assert.Throws<ArgumentException>(() => EventInventoryFactory.GenerateEventSeats(@event, wrongVenue));
        Assert.Throws<ArgumentException>(() => EventInventoryFactory.GenerateEventSeats(@event, wrongVersion));
    }

    [Fact]
    public void Initial_inventory_can_be_built_after_sales_start_unless_manual_inventory_is_sold_or_ticketed()
    {
        var @event = EventOf([]);
        var seat = EventSeat.CreateAvailable(EventId, "seat-a", "zone-a", "A-1");

        Assert.True(EventInventoryFactory.CanReplaceInventory(@event, null, [], false, SalesStart.AddDays(1)));
        Assert.True(EventInventoryFactory.CanReplaceInventory(@event, null, [seat], false, SalesStart.AddDays(1)));
        Assert.False(EventInventoryFactory.CanReplaceInventory(@event, null, [seat], true, SalesStart.AddDays(-1)));

        seat.Sell(PurchaseHolding(seat), SalesStart.AddDays(-2));
        Assert.False(EventInventoryFactory.CanReplaceInventory(@event, null, [seat], false, SalesStart.AddDays(-1)));
    }

    [Fact]
    public void Marked_inventory_can_only_be_replaced_before_sales_start_without_sold_seats_or_tickets()
    {
        var @event = EventOf([]);
        var marker = new EventInventorySnapshot(EventId, VenueId, 2);
        var seat = EventSeat.CreateAvailable(EventId, "seat-a", "zone-a", "A-1");

        Assert.True(EventInventoryFactory.CanReplaceInventory(@event, marker, [seat], false, SalesStart.AddDays(-1)));
        Assert.False(EventInventoryFactory.CanReplaceInventory(@event, marker, [seat], false, SalesStart));
        Assert.False(EventInventoryFactory.CanReplaceInventory(@event, marker, [seat], true, SalesStart.AddDays(-1)));

        seat.Sell(PurchaseHolding(seat), SalesStart.AddDays(-2));
        Assert.False(EventInventoryFactory.CanReplaceInventory(@event, marker, [seat], false, SalesStart.AddDays(-1)));
    }

    private static Event EventOf(IReadOnlyList<EventZone> zones) => new(
        EventId,
        1,
        "Test event",
        "Test artist",
        VenueId,
        3,
        SalesStart.AddDays(1),
        SalesStart,
        SalesStart.AddDays(2),
        zones);

    private static BookingService.Domain.Purchases.PurchaseSession PurchaseHolding(EventSeat seat)
    {
        var purchase = BookingService.Domain.Purchases.PurchaseSession.Start(
            seat.EventId, "Buyer", "buyer@example.com", SalesStart.AddDays(-2), TimeSpan.FromMinutes(10));
        purchase.Hold(seat.EventId, seat.Id, 1, SalesStart.AddDays(-2));
        return purchase;
    }
}
