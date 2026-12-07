using BookingService.Domain.Venues;

namespace BookingService.Application.Abstractions;

/// <summary>Reads one immutable venue map version. A missing map returns null so it can be retried by a later scan.</summary>
public interface IVenueMapSource
{
    Task<VenueMap?> GetMapAsync(Guid venueId, int version, CancellationToken cancellationToken);
}
