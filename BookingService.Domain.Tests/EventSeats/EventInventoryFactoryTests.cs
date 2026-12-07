using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Domain.Tests.EventSeats;

public class EventInventoryFactoryTests
{
    private static readonly Event Event = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        1,
        "Rock Fest",
        "The Rockers",
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        3,
        new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc),
        [new EventZone("floor", "Floor", 65_000), new EventZone("box", "Box", 90_000)]);

    [Fact]
    public void Generates_one_available_event_seat_per_venue_seat_of_a_priced_zone()
    {
        VenueSeat[] venueSeats =
        [
            new("s-a-1", "floor", "1", "A"),
            new("s-a-2", "floor", "2", "A"),
            new("s-box-1", "box", "B-1", null)
        ];

        var eventSeats = EventInventoryFactory.GenerateEventSeats(Event, venueSeats);

        Assert.Equal(venueSeats.Length, eventSeats.Count);
        Assert.All(eventSeats.Zip(venueSeats), pair =>
        {
            var (eventSeat, venueSeat) = pair;
            Assert.Equal(Event.Id, eventSeat.EventId);
            Assert.Equal(venueSeat.Id, eventSeat.VenueSeatId);
            Assert.Equal(venueSeat.ZoneId, eventSeat.ZoneId);
            Assert.Equal(venueSeat.Label, eventSeat.Label);
            Assert.Equal(venueSeat.Row, eventSeat.Row);
            Assert.Equal(EventSeatStatus.Available, eventSeat.Status);
        });
    }

    [Fact]
    public void Leaves_out_seats_without_a_zone_or_in_a_zone_the_event_does_not_sell()
    {
        VenueSeat[] venueSeats =
        [
            new("s-a-1", "floor", "1", "A"),
            new("s-x-1", null, "X1", null),
            new("s-vip-1", "vip", "V1", null),
            new("s-f-1", "FLOOR", "F1", null)
        ];

        var eventSeats = EventInventoryFactory.GenerateEventSeats(Event, venueSeats);

        Assert.Equal(["s-a-1"], eventSeats.Select(seat => seat.VenueSeatId));
    }

    [Fact]
    public void Generates_no_event_seats_for_a_venue_without_seats()
    {
        Assert.Empty(EventInventoryFactory.GenerateEventSeats(Event, []));
    }
}
