using BookingService.Domain.Venues;

namespace BookingService.Infrastructure.Persistence;

/// <summary>
/// Seats of the default event's venue for the in-memory fallback and the tests: 50 seats (A-1..A-50) in one zone.
/// The ids are the ones PostgreSQL rows inserted before VenueService was integrated still reference.
/// </summary>
public static class InMemoryVenueSeatCatalog
{
    /// <summary>
    /// Zone that owns the default event's 50 venue seats.
    /// </summary>
    public const string DefaultZoneId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";

    /// <summary>
    /// The 50 venue seats (A-1..A-50) of the default event's venue.
    /// </summary>
    public static IReadOnlyList<VenueSeat> DefaultVenueSeats { get; } = Enumerable.Range(1, 50)
        .Select(n => new VenueSeat($"{n:D8}-0000-0000-0000-000000000000", DefaultZoneId, $"A-{n}", null))
        .ToList();
}
