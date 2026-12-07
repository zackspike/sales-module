using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PostgresEventCatalogTests : IDisposable
{
    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly List<Guid> _eventIds = [];

    public PostgresEventCatalogTests(PostgresFixture postgres)
    {
        _options = postgres.Options;
    }

    public void Dispose()
    {
        using var db = new BookingDbContext(_options);
        db.Events.Where(e => _eventIds.Contains(e.Id)).ExecuteDelete();
    }

    [Fact]
    public async Task Stored_event_is_found_with_its_sales_window()
    {
        var @event = new Event(
            Guid.NewGuid(),
            4,
            "Catalog test",
            "Test Artist",
            Guid.NewGuid(),
            1,
            new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc),
            [new EventZone("z-pit", "Pit", 65000)]);
        await using (var db = new BookingDbContext(_options))
        {
            db.Events.Add(@event);
            await db.SaveChangesAsync();
        }
        _eventIds.Add(@event.Id);

        await using var context = new BookingDbContext(_options);
        var found = await new PostgresEventCatalog(context).FindAsync(@event.Id, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(@event.SalesStartAtUtc, found.SalesStartAtUtc);
        Assert.Equal(@event.SalesEndAtUtc, found.SalesEndAtUtc);
        Assert.Equal(@event.Zones, found.Zones);
    }

    [Fact]
    public async Task Unknown_event_is_not_found()
    {
        await using var context = new BookingDbContext(_options);

        Assert.Null(await new PostgresEventCatalog(context).FindAsync(Guid.NewGuid(), CancellationToken.None));
    }
}
