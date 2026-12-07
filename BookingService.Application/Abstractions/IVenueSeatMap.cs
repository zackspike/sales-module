using BookingService.Domain.Venues;

namespace BookingService.Application.Abstractions;

/// <summary>
/// Data from VenueService. Read-only. The seats of a venue's seat map; a map version never changes, so a version
/// read once stays right.
/// </summary>
public interface IVenueSeatMap
{
    /// <summary>
    /// Returns the seats of version <paramref name="mapVersion"/> of the venue's seat map, or null if VenueService has
    /// no such venue, map or version.
    /// </summary>
    Task<IReadOnlyList<VenueSeat>?> GetSeatsAsync(Guid venueId, int mapVersion, CancellationToken cancellationToken);
}
