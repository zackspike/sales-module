using BookingService.Domain.Events;
using BookingService.Domain.Venues;

namespace BookingService.Domain.EventSeats;

public static class EventInventoryFactory
{
    public static List<EventSeat> GenerateEventSeats(Event @event, VenueMap venueMap)
    {
        if (!Guid.TryParse(venueMap.VenueId, out var venueId) || venueId != @event.VenueId)
        {
            throw new ArgumentException("The venue map does not belong to the event's venue.", nameof(venueMap));
        }

        if (venueMap.Version != @event.VenueMapVersion)
        {
            throw new ArgumentException("The venue map version does not match the event's pinned version.", nameof(venueMap));
        }

        var pricedZoneIds = @event.Zones
            .Select(zone => zone.VenueZoneId)
            .ToHashSet(StringComparer.Ordinal);
        var mapZoneIds = venueMap.ZoneIds.ToHashSet(StringComparer.Ordinal);

        return venueMap.Seats
            .Where(seat => seat.ZoneId is { } zoneId
                && pricedZoneIds.Contains(zoneId)
                && mapZoneIds.Contains(zoneId))
            .Select(seat => EventSeat.CreateAvailable(@event.Id, seat.Id, seat.ZoneId!, seat.SeatNumber))
            .ToList();
    }

    public static bool CanReplaceInventory(
        Event @event,
        EventInventorySnapshot? currentSnapshot,
        IReadOnlyCollection<EventSeat> currentSeats,
        bool hasTickets,
        DateTime nowUtc)
    {
        if (hasTickets || currentSeats.Any(seat => seat.Status == EventSeatStatus.Sold))
        {
            return false;
        }

        // A missing marker means this is the first build. Existing unsold manual seats may be replaced
        // regardless of the sales start; sold/ticketed manual inventory is protected above.
        if (currentSnapshot is null)
        {
            return true;
        }

        return nowUtc < @event.SalesStartAtUtc;
    }
}
