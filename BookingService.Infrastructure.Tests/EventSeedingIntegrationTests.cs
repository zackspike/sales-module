using BookingService.Domain.EventSeats;
using BookingService.Infrastructure.Persistence;

namespace BookingService.Infrastructure.Tests;

public class EventSeedingIntegrationTests
{
    [Fact]
    public async Task Event_catalog_and_seat_repository_seed_consistent_inventory()
    {
        // Arrange & Act (APP-03 / DOM-03)
        var catalog = new InMemoryEventCatalog();
        var repository = new InMemoryEventSeatRepository(seedDefaultInventory: true);

        var defaultEvent = InMemoryEventCatalog.DefaultEvent;

        // Assert: Event exists in catalog with contract specification (ALIGN-01)
        Assert.True(await catalog.ExistsAsync(defaultEvent.Id, CancellationToken.None));
        var fetchedEvent = InMemoryEventCatalog.DefaultEvent;
        Assert.NotNull(fetchedEvent);
        Assert.Equal("Rock Fest 2026", fetchedEvent.Name);
        Assert.Equal("The Rockers", fetchedEvent.Artist);

        // Assert: Venue seats match the default inventory legend (A-1..A-50)
        var venueSeats = InMemoryDefaultInventory.DefaultVenueSeats;
        Assert.Equal(50, venueSeats.Count);
        Assert.Equal("A-1", venueSeats[0].SeatNumber);
        Assert.Equal("A-50", venueSeats[^1].SeatNumber);
        Assert.All(venueSeats, vs => Assert.Equal(InMemoryDefaultInventory.DefaultZoneId, vs.ZoneId));

        // Assert: Event seats exist in repository matching the venue seats (DOM-03 / APP-03)
        var seats = await repository.GetByEventAsync(defaultEvent.Id, CancellationToken.None);
        Assert.Equal(venueSeats.Count, seats.Count);
        Assert.Equal(venueSeats.Select(vs => vs.Id).Order(), seats.Select(s => s.VenueSeatId).Order());

        // Assert: All seats are initial Available inventory
        Assert.All(seats, s =>
        {
            Assert.Equal(EventSeatStatus.Available, s.Status);
            Assert.Equal(defaultEvent.Id, s.EventId);
            Assert.Equal(InMemoryDefaultInventory.DefaultZoneId, s.ZoneId);
            Assert.Equal(InMemoryDefaultInventory.DefaultVenueSeats.Single(v => v.Id == s.VenueSeatId).SeatNumber, s.SeatNumber);
            Assert.NotEqual(Guid.Empty, s.Id);
        });
    }
}
