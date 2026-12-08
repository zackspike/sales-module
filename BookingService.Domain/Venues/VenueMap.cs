namespace BookingService.Domain.Venues;

public sealed record VenueMap(
    string VenueId,
    int Version,
    IReadOnlyCollection<string> ZoneIds,
    IReadOnlyCollection<VenueSeat> Seats);
