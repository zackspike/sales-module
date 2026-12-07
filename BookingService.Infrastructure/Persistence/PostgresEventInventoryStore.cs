using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

/// <summary>
/// Event inventories in <c>event_seats</c>; each event row records the venue and map version its seats came from.
/// </summary>
public sealed class PostgresEventInventoryStore : IEventInventoryStore
{
    private readonly BookingDbContext _dbContext;

    public PostgresEventInventoryStore(BookingDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<PendingEventInventory>> GetPendingAsync(CancellationToken cancellationToken)
    {
        var pending = await _dbContext.Events
            .AsNoTracking()
            .Where(e => EF.Property<int?>(e, EventConfiguration.InventoryVenueMapVersion) == null
                || EF.Property<int?>(e, EventConfiguration.InventoryVenueMapVersion) != e.VenueMapVersion
                || EF.Property<Guid?>(e, EventConfiguration.InventoryVenueId) != e.VenueId)
            .Select(e => new { Event = e, HasInventory = _dbContext.EventSeats.Any(s => s.EventId == e.Id) })
            .ToListAsync(cancellationToken);

        return pending.Select(p => new PendingEventInventory(p.Event, p.HasInventory)).ToList();
    }

    public async Task<bool> ReplaceAsync(Event @event, IReadOnlyList<EventSeat> seats, CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        // The event's row lock serializes instances building the same inventory; the second one finds it built.
        var alreadyBuilt = await _dbContext.Database
            .SqlQuery<bool>($"""
                SELECT ("InventoryVenueId" = {@event.VenueId} AND "InventoryVenueMapVersion" = {@event.VenueMapVersion})
                       IS TRUE AS "Value"
                FROM events WHERE "Id" = {@event.Id}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (alreadyBuilt)
        {
            return true;
        }

        if (await _dbContext.EventSeats.AnyAsync(
                s => s.EventId == @event.Id && s.Status == EventSeatStatus.Sold, cancellationToken))
        {
            return false;
        }

        await _dbContext.EventSeats.Where(s => s.EventId == @event.Id).ExecuteDeleteAsync(cancellationToken);
        _dbContext.EventSeats.AddRange(seats);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE events SET "InventoryVenueId" = {@event.VenueId}, "InventoryVenueMapVersion" = {@event.VenueMapVersion}
            WHERE "Id" = {@event.Id}
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();
        return true;
    }
}
