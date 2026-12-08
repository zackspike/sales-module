using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence;

namespace BookingService.Infrastructure.Tests;

public class InMemoryEventCatalogTests
{
    private readonly InMemoryEventCatalog _catalog = new();

    [Fact]
    public async Task Known_event_exists()
    {
        Assert.True(await _catalog.ExistsAsync(
            InMemoryEventCatalog.DefaultEvent.Id,
            CancellationToken.None));
    }

    [Fact]
    public async Task Unknown_event_does_not_exist()
    {
        Assert.False(await _catalog.ExistsAsync(
            Guid.NewGuid(),
            CancellationToken.None));
    }

    [Fact]
    public async Task Known_event_is_found_and_on_sale_now()
    {
        var found = await _catalog.FindAsync(InMemoryEventCatalog.DefaultEvent.Id, CancellationToken.None);

        Assert.Equal(InMemoryEventCatalog.DefaultEvent, found);
        Assert.Equal(EventSalesState.Open, found!.SalesStateAt(DateTime.UtcNow));
    }

    [Fact]
    public async Task Unknown_event_is_not_found()
    {
        Assert.Null(await _catalog.FindAsync(Guid.NewGuid(), CancellationToken.None));
    }
}
