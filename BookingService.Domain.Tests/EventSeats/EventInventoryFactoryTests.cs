using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Domain.Tests.EventSeats;

public class EventInventoryFactoryTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void Generates_one_available_event_seat_per_venue_seat()
    {
        const string zoneA = "zone-a";
        const string zoneB = "zone_b";
        VenueSeat[] venueSeats =
        [
            new("seat-1", zoneA, "A-1", "A"),
            new("seat_2", zoneA, "A-2", "A"),
            new("seat3", zoneB, "B-1", null) // outside a row, as VenueService's map allows
        ];

        var eventSeats = EventInventoryFactory.GenerateEventSeats(EventId, venueSeats);

        Assert.Equal(venueSeats.Length, eventSeats.Count);
        Assert.All(eventSeats.Zip(venueSeats), pair =>
        {
            var (eventSeat, venueSeat) = pair;
            Assert.Equal(EventId, eventSeat.EventId);
            Assert.Equal(venueSeat.Id, eventSeat.VenueSeatId);
            Assert.Equal(venueSeat.ZoneId, eventSeat.ZoneId);
            Assert.Equal(venueSeat.Label, eventSeat.Label);
            Assert.Equal(venueSeat.Row, eventSeat.Row);
            Assert.Equal(EventSeatStatus.Available, eventSeat.Status);
        });
    }

    [Fact]
    public void Generates_no_event_seats_for_a_venue_without_seats()
    {
        var eventSeats = EventInventoryFactory.GenerateEventSeats(EventId, []);

        Assert.Empty(eventSeats);
    }
}
