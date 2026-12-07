using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PostgresEventInventoryStoreTests : IDisposable
{
    private static readonly VenueSeat[] Map = [new("s-1", "floor", "1", "A"), new("s-2", "floor", "2", "A")];

    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly List<Guid> _eventIds = [];

    public PostgresEventInventoryStoreTests(PostgresFixture postgres)
    {
        _options = postgres.Options;
    }

    public void Dispose()
    {
        using var db = new BookingDbContext(_options);
        db.Tickets.Where(t => db.EventSeats.Any(s => s.Id == t.EventSeatId && _eventIds.Contains(s.EventId))).ExecuteDelete();
        db.EventSeats.Where(s => _eventIds.Contains(s.EventId)).ExecuteDelete();
        db.Events.Where(e => _eventIds.Contains(e.Id)).ExecuteDelete();
    }

    [Fact]
    public async Task A_new_event_is_pending_until_its_inventory_is_built()
    {
        var @event = await StoreEventAsync();

        Assert.Contains(await PendingAsync(), p => p.Event.Id == @event.Id && !p.HasInventory);

        Assert.True(await ReplaceAsync(@event));

        Assert.DoesNotContain(await PendingAsync(), p => p.Event.Id == @event.Id);
        Assert.Equal(["s-1", "s-2"], (await SeatsAsync(@event.Id)).Select(s => s.VenueSeatId).Order());
    }

    [Fact]
    public async Task A_new_map_version_makes_the_event_pending_again_and_replaces_its_seats()
    {
        var @event = await StoreEventAsync();
        Assert.True(await ReplaceAsync(@event));

        var moved = @event with { Version = 2, VenueMapVersion = 4 };
        await StoreAsync(moved);
        Assert.Contains(await PendingAsync(), p => p.Event.Id == @event.Id && p.HasInventory);

        Assert.True(await ReplaceAsync(moved, [new("s-9", "floor", "9", null)]));

        Assert.Equal(["s-9"], (await SeatsAsync(@event.Id)).Select(s => s.VenueSeatId));
    }

    [Fact]
    public async Task Building_an_inventory_that_is_already_built_keeps_the_seats()
    {
        var @event = await StoreEventAsync();
        Assert.True(await ReplaceAsync(@event));
        var before = (await SeatsAsync(@event.Id)).Select(s => s.Id).Order().ToList();

        Assert.True(await ReplaceAsync(@event));

        Assert.Equal(before, (await SeatsAsync(@event.Id)).Select(s => s.Id).Order());
    }

    [Fact]
    public async Task An_inventory_with_a_sold_seat_is_kept()
    {
        var @event = await StoreEventAsync();
        Assert.True(await ReplaceAsync(@event));
        await using (var db = new BookingDbContext(_options))
        {
            var seat = await db.EventSeats.FirstAsync(s => s.EventId == @event.Id);
            seat.Sell(TestPurchasesOf(seat), DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var moved = @event with { Version = 2, VenueMapVersion = 4 };
        await StoreAsync(moved);

        Assert.False(await ReplaceAsync(moved, [new("s-9", "floor", "9", null)]));
        Assert.Equal(["s-1", "s-2"], (await SeatsAsync(@event.Id)).Select(s => s.VenueSeatId).Order());
    }

    private static Domain.Purchases.PurchaseSession TestPurchasesOf(EventSeat seat)
    {
        var purchase = Domain.Purchases.PurchaseSession.Start(
            seat.EventId, "Jane Doe", "jane.doe@example.com", DateTime.UtcNow, TimeSpan.FromMinutes(10));
        purchase.Hold(seat.EventId, seat.Id, maxSeats: 1, DateTime.UtcNow);
        return purchase;
    }

    private async Task<Event> StoreEventAsync()
    {
        var @event = new Event(
            Guid.NewGuid(),
            1,
            "Inventory test",
            "Test Artist",
            Guid.NewGuid(),
            3,
            DateTime.UtcNow.AddDays(30),
            DateTime.UtcNow.AddDays(1),
            DateTime.UtcNow.AddDays(29),
            [new EventZone("floor", "Floor", 65_000)]);
        _eventIds.Add(@event.Id);
        await StoreAsync(@event);
        return @event;
    }

    private async Task StoreAsync(Event @event)
    {
        await using var db = new BookingDbContext(_options);
        Assert.True(await new PostgresEventReplica(db).UpsertAsync(@event, CancellationToken.None));
    }

    private async Task<IReadOnlyList<PendingEventInventory>> PendingAsync()
    {
        await using var db = new BookingDbContext(_options);
        return await new PostgresEventInventoryStore(db).GetPendingAsync(CancellationToken.None);
    }

    private async Task<bool> ReplaceAsync(Event @event, VenueSeat[]? map = null)
    {
        await using var db = new BookingDbContext(_options);
        return await new PostgresEventInventoryStore(db).ReplaceAsync(
            @event, EventInventoryFactory.GenerateEventSeats(@event, map ?? Map), CancellationToken.None);
    }

    private async Task<List<EventSeat>> SeatsAsync(Guid eventId)
    {
        await using var db = new BookingDbContext(_options);
        return await db.EventSeats.AsNoTracking().Where(s => s.EventId == eventId).ToListAsync();
    }
}
