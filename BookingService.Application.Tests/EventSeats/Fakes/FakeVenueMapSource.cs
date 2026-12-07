using BookingService.Application.Abstractions;
using BookingService.Domain.Venues;

namespace BookingService.Application.Tests.EventSeats.Fakes;

public sealed class FakeVenueMapSource : IVenueMapSource
{
    private readonly Dictionary<(Guid VenueId, int Version), VenueMap> _maps = [];

    public List<(Guid VenueId, int Version)> RequestedMaps { get; } = [];

    public void Add(Guid venueId, VenueMap map) => _maps[(venueId, map.Version)] = map;

    public Task<VenueMap?> GetMapAsync(Guid venueId, int version, CancellationToken cancellationToken)
    {
        RequestedMaps.Add((venueId, version));
        return Task.FromResult(_maps.GetValueOrDefault((venueId, version)));
    }
}
