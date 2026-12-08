using BookingService.Domain.Events;
using BookingService.Domain.Venues;

namespace BookingService.Infrastructure.Persistence;

/// <summary>Fixture inventory for the in-memory fallback and integration-test data.</summary>
public static class InMemoryDefaultInventory
{
    public const string DefaultZoneId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";

    public static IReadOnlyList<VenueSeat> DefaultVenueSeats { get; } = Enumerable.Range(1, 50)
        .Select(number => new VenueSeat(
            $"{number:D8}-0000-0000-0000-000000000000",
            DefaultZoneId,
            number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "A"))
        .ToArray();

    public static VenueMap MapFor(Event @event) =>
        new(@event.VenueId.ToString(), @event.VenueMapVersion, [DefaultZoneId], DefaultVenueSeats);
}
