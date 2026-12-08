namespace BookingService.Domain.Events;

/// <summary>
/// Booking's copy of an event owned by EventService, as its <c>events.lifecycle</c> contract describes it.
/// Holds only what Booking uses: no organizer, description or poster.
/// </summary>
/// <param name="Version">EventService's version of the event; it goes up by 1 with every change.</param>
/// <param name="VenueMapVersion">Version of the venue's seat map that <paramref name="Zones"/> come from; it never changes.</param>
/// <param name="SalesStartAtUtc">First instant of the sales window.</param>
/// <param name="SalesEndAtUtc">End of the sales window: from this instant on the event is no longer on sale.</param>
/// <param name="Zones">The zones of that seat map and their prices.</param>
public sealed record Event(
    Guid Id,
    long Version,
    string Name,
    string Artist,
    Guid VenueId,
    int VenueMapVersion,
    DateTime StartsAtUtc,
    DateTime SalesStartAtUtc,
    DateTime SalesEndAtUtc,
    IReadOnlyList<EventZone> Zones)
{
    /// <summary>
    /// The event is on sale while <c>SalesStartAtUtc &lt;= nowUtc &lt; SalesEndAtUtc</c>. Decided by the clock only:
    /// EventService sends no message when sales open or close.
    /// </summary>
    public EventSalesState SalesStateAt(DateTime nowUtc)
    {
        if (nowUtc < SalesStartAtUtc)
        {
            return EventSalesState.NotOpen;
        }

        return nowUtc < SalesEndAtUtc ? EventSalesState.Open : EventSalesState.Closed;
    }

    /// <summary>
    /// The priced zone whose <see cref="EventZone.VenueZoneId"/> is <paramref name="venueZoneId"/> (ordinal, as
    /// VenueService's ids are), or null when none is: a seat saved before the venue ids became strings matches no zone.
    /// </summary>
    public EventZone? ZoneOf(string venueZoneId) =>
        Zones.FirstOrDefault(zone => string.Equals(zone.VenueZoneId, venueZoneId, StringComparison.Ordinal));
}
