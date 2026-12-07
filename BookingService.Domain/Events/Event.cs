namespace BookingService.Domain.Events;

/// <summary>
/// Booking's copy of an event owned by EventService, as its <c>events.lifecycle</c> contract describes it.
/// Holds only what Booking uses: no organizer, description or poster.
/// </summary>
/// <param name="Version">EventService's version of the event; it goes up by 1 with every change.</param>
/// <param name="VenueMapVersion">Version of the venue's seat map that <paramref name="Zones"/> come from; it never changes.</param>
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
    /// Where <paramref name="nowUtc"/> falls in the sales window: on sale from <see cref="SalesStartAtUtc"/>
    /// (inclusive) to <see cref="SalesEndAtUtc"/> (exclusive), by the clock, never by a message.
    /// </summary>
    public EventSalesStatus SalesStatusAt(DateTime nowUtc) =>
        nowUtc < SalesStartAtUtc ? EventSalesStatus.NotOpen
        : nowUtc < SalesEndAtUtc ? EventSalesStatus.Open
        : EventSalesStatus.Closed;
}

/// <summary>Whether an event can be bought at a given moment.</summary>
public enum EventSalesStatus
{
    /// <summary>Sales have not opened yet.</summary>
    NotOpen,

    /// <summary>The event is on sale.</summary>
    Open,

    /// <summary>Sales have closed.</summary>
    Closed
}
