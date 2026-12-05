using BookingService.Domain.EventSeats;
using BookingService.Domain.Purchases;
using BookingService.Infrastructure.Persistence;

namespace BookingService.Infrastructure.Tests;

public class InMemoryEventSeatRepositoryTests
{
    private static readonly Guid RockFestId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly InMemoryEventSeatRepository _repository = new(seedDefaultInventory: true);

    [Fact]
    public async Task SeedDefaultInventory_creates_50_available_seats_for_default_event()
    {
        var seats = await _repository.GetByEventAsync(RockFestId, CancellationToken.None);

        Assert.Equal(50, seats.Count);
        Assert.All(seats, s =>
        {
            Assert.Equal(RockFestId, s.EventId);
            Assert.Equal(EventSeatStatus.Available, s.Status);
        });
        Assert.Single(seats, s => s.VenueSeatId == InMemoryVenueSeatCatalog.DefaultVenueSeats[0].Id);
    }

    [Fact]
    public async Task Unknown_event_has_no_seats()
    {
        Assert.Empty(await _repository.GetByEventAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task GetByEvent_returns_a_fresh_list_of_the_live_seats()
    {
        var before = await _repository.GetByEventAsync(RockFestId, CancellationToken.None);
        var seat = before.First();

        var nowUtc = DateTime.UtcNow;
        var purchase = PurchaseSession.Start(RockFestId, "Jane Doe", "jane@example.com", nowUtc, TimeSpan.FromMinutes(10));
        purchase.Hold(RockFestId, seat.Id, maxSeats: 1, nowUtc);
        seat.Sell(purchase, nowUtc);

        var after = await _repository.GetByEventAsync(RockFestId, CancellationToken.None);

        Assert.NotSame(before, after);
        Assert.Equal(50, after.Count);
        Assert.Same(seat, after.First());
        Assert.Equal(EventSeatStatus.Sold, after.First().Status);
    }

    [Fact]
    public async Task Seat_is_found_only_within_its_event()
    {
        var seat = (await _repository.GetByEventAsync(RockFestId, CancellationToken.None)).First();

        Assert.Same(seat, await _repository.GetByIdAsync(RockFestId, seat.Id, CancellationToken.None));
        Assert.Null(await _repository.GetByIdAsync(Guid.NewGuid(), seat.Id, CancellationToken.None));
    }

}
