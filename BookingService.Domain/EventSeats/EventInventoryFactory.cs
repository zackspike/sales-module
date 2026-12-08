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
            .Select(seat => EventSeat.CreateAvailable(
                @event.Id,
                seat.Id,
                seat.ZoneId!,
                seat.Label,
                seat.Row))
            .ToList();
    }

    /// <summary>
    /// Whether the event's seats may be replaced by a new build. Never once a seat is sold or ticketed. Before sales
    /// open nobody can hold a seat, so any inventory may be rebuilt; after that, replacing seats would drop the ones
    /// fans are holding, so only an event without seats gets its first build.
    /// </summary>
    public static bool CanReplaceInventory(
        Event @event,
        IReadOnlyCollection<EventSeat> currentSeats,
        bool hasTickets,
        DateTime nowUtc)
    {
        if (hasTickets || currentSeats.Any(seat => seat.Status == EventSeatStatus.Sold))
        {
            return false;
        }

        return nowUtc < @event.SalesStartAtUtc || currentSeats.Count == 0;
    }
}
