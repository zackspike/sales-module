namespace BookingService.Domain.EventSeats;

public sealed record EventInventorySnapshot(Guid EventId, Guid VenueId, int VenueMapVersion);
