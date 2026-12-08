using BookingService.Domain.Events;

namespace BookingService.Domain.EventSeats;

/// <summary>
/// What an event's inventory was built from: the pinned venue map and the event's priced zones, which choose its
/// seats. Any difference means the inventory is out of date.
/// </summary>
/// <param name="PricedZoneIds">The priced zones' venue zone ids, sorted and comma-joined (ids never contain commas).</param>
public sealed record EventInventorySnapshot(Guid EventId, Guid VenueId, int VenueMapVersion, string PricedZoneIds)
{
    public static EventInventorySnapshot For(Event @event) => new(
        @event.Id,
        @event.VenueId,
        @event.VenueMapVersion,
        string.Join(',', @event.Zones.Select(zone => zone.VenueZoneId).Distinct().Order(StringComparer.Ordinal)));
}
