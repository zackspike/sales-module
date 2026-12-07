using BookingService.Domain.Events;
using BookingService.Domain.Venues;

namespace BookingService.Domain.EventSeats;

/// <summary>
/// Builds the inventory of an event from the seats of its pinned seat map (VenueService). Only seats whose zone is
/// one of the event's priced zones are on sale: a seat without a zone, or in a zone the event does not sell, is left
/// out.
/// </summary>
public static class EventInventoryFactory
{
    public static List<EventSeat> GenerateEventSeats(Event @event, IEnumerable<VenueSeat> venueSeats)
    {
        var pricedZones = @event.Zones.Select(zone => zone.VenueZoneId).ToHashSet(StringComparer.Ordinal);

        return venueSeats
            .Where(venueSeat => venueSeat.ZoneId is not null && pricedZones.Contains(venueSeat.ZoneId))
            .Select(venueSeat => EventSeat.CreateAvailable(
                @event.Id, venueSeat.Id, venueSeat.ZoneId!, venueSeat.Label, venueSeat.Row))
            .ToList();
    }
}
