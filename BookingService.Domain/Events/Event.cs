namespace BookingService.Domain.Events;

// Note: the sales window (SalesStartAtUtc/SalesEndAtUtc) is not enforced by any use case yet.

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
    IReadOnlyList<EventZone> Zones);
