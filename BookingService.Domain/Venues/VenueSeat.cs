namespace BookingService.Domain.Venues;

/// <summary>
/// A seat of a venue's seat map, as VenueService draws it in the pinned map version.
/// Ids are VenueService's strings, stable across map versions.
/// </summary>
/// <param name="ZoneId">The seat's zone; null when the map leaves it outside every zone.</param>
public sealed record VenueSeat(
    string Id,
    string? ZoneId,
    string Label,
    string? Row);
