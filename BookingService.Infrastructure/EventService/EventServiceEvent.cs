using System.Text.Json;
using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence.Configurations;

namespace BookingService.Infrastructure.EventService;

/// <summary>
/// The event as EventService sends it, both from <c>GET /api/v1/events/{id}</c> and inside every
/// <c>events.lifecycle</c> message. Only the fields Booking keeps are read; every one of them is nullable so a
/// missing field is told apart from a default value.
/// </summary>
internal sealed record EventServiceEvent(
    Guid? Id,
    long? Version,
    string? Name,
    string? Artist,
    Guid? VenueId,
    int? VenueMapVersion,
    DateTimeOffset? EventStartsAt,
    EventServiceSalesWindow? SalesWindow,
    List<EventServiceZone?>? Zones)
{
    /// <summary>EventService's JSON: <c>snake_case</c>.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>
    /// Booking's copy of the event, or null when a field Booking needs is missing, or a text is longer than
    /// Booking stores (it could never be saved, and would be retried forever).
    /// </summary>
    public Event? ToDomain()
    {
        if (Id is not { } id
            || Version is not { } version
            || Name is null
            || Artist is null
            || TextOverLimit() is not null
            || VenueId is not { } venueId
            || VenueMapVersion is not { } venueMapVersion
            || EventStartsAt is not { } startsAt
            || SalesWindow is not { StartsAt: { } salesStartAt, EndsAt: { } salesEndAt }
            || Zones is null)
        {
            return null;
        }

        var zones = new List<EventZone>(Zones.Count);
        foreach (var zone in Zones)
        {
            if (zone is not { VenueZoneId: { } zoneId, Name: { } zoneName, Price: { } price })
            {
                return null;
            }

            zones.Add(new EventZone(zoneId, zoneName, price));
        }

        return new Event(
            id,
            version,
            Name!,
            Artist!,
            venueId,
            venueMapVersion,
            startsAt.UtcDateTime,
            salesStartAt.UtcDateTime,
            salesEndAt.UtcDateTime,
            zones);
    }

    /// <summary>
    /// The first field longer than Booking stores (<c>name</c> or <c>artist</c>), or null. EventService enforces
    /// the same limit, so a field over it is a producer bug, told apart in the logs from an unreadable event.
    /// </summary>
    public string? TextOverLimit() =>
        IsTooLong(Name) ? "name" : IsTooLong(Artist) ? "artist" : null;

    // EventService and Postgres both count characters (code points), not UTF-16 units: an emoji counts once.
    private static bool IsTooLong(string? text) =>
        text is not null && text.EnumerateRunes().Count() > EventConfiguration.MaxTextLength;
}

internal sealed record EventServiceSalesWindow(DateTimeOffset? StartsAt, DateTimeOffset? EndsAt);

internal sealed record EventServiceZone(string? VenueZoneId, string? Name, long? Price);
