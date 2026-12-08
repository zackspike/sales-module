using System.Runtime.CompilerServices;
using System.Text;
using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

public sealed class PostgresEventSeatRepository : IEventSeatRepository
{
    private readonly BookingDbContext _dbContext;

    public PostgresEventSeatRepository(BookingDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyCollection<EventSeat>> GetByEventAsync(
        Guid eventId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.EventSeats
            .AsNoTracking()
            .Where(s => s.EventId == eventId)
            .ToListAsync(cancellationToken);
    }

    public Task<EventSeat?> GetByIdAsync(
        Guid eventId,
        Guid eventSeatId,
        CancellationToken cancellationToken)
    {
        return _dbContext.EventSeats
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.EventId == eventId && s.Id == eventSeatId,
                cancellationToken);
    }

    public Task<EventInventorySnapshot?> GetInventorySnapshotAsync(
        Guid eventId,
        CancellationToken cancellationToken) =>
        _dbContext.EventInventorySnapshots
            .AsNoTracking()
            .FirstOrDefaultAsync(snapshot => snapshot.EventId == eventId, cancellationToken);

    public Task<bool> HasTicketsAsync(Guid eventId, CancellationToken cancellationToken) =>
        _dbContext.Tickets.AnyAsync(
            ticket => _dbContext.EventSeats.Any(seat => seat.EventId == eventId && seat.Id == ticket.EventSeatId),
            cancellationToken);

    public async Task<bool> TryReplaceInventoryAsync(
        Event @event,
        EventInventorySnapshot? expectedSnapshot,
        IReadOnlyCollection<EventSeat> replacement,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var currentEvent = await _dbContext.Events
            .FromSqlInterpolated($"SELECT * FROM events WHERE \"Id\" = {@event.Id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (currentEvent is null
            || currentEvent.Version != @event.Version
            || currentEvent.VenueId != @event.VenueId
            || currentEvent.VenueMapVersion != @event.VenueMapVersion)
        {
            return false;
        }

        var currentSnapshot = await _dbContext.EventInventorySnapshots
            .FirstOrDefaultAsync(snapshot => snapshot.EventId == @event.Id, cancellationToken);
        if (currentSnapshot != expectedSnapshot)
        {
            return false;
        }

        var currentSeats = await _dbContext.EventSeats
            .FromSqlInterpolated($"SELECT event_seats.*, event_seats.xmin FROM event_seats WHERE \"EventId\" = {@event.Id} FOR UPDATE")
            .ToListAsync(cancellationToken);
        var hasTickets = await _dbContext.Tickets.AnyAsync(
            ticket => _dbContext.EventSeats.Any(seat => seat.EventId == @event.Id && seat.Id == ticket.EventSeatId),
            cancellationToken);
        if (!EventInventoryFactory.CanReplaceInventory(
                currentEvent, currentSnapshot, currentSeats, hasTickets, DateTime.UtcNow))
        {
            return false;
        }

        if (replacement.Any(seat => seat.EventId != @event.Id))
        {
            throw new ArgumentException("Every replacement seat must belong to the requested event.", nameof(replacement));
        }

        await _dbContext.EventSeats
            .Where(seat => seat.EventId == @event.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await _dbContext.EventInventorySnapshots
            .Where(snapshot => snapshot.EventId == @event.Id)
            .ExecuteDeleteAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();

        _dbContext.EventInventorySnapshots.Add(
            new EventInventorySnapshot(@event.Id, @event.VenueId, @event.VenueMapVersion));
        await _dbContext.SaveChangesAsync(cancellationToken);

        var distinctSeats = replacement
            .DistinctBy(seat => seat.VenueSeatId, StringComparer.Ordinal)
            .ToArray();
        for (var offset = 0; offset < distinctSeats.Length; offset += InsertBatchSize)
        {
            var batch = distinctSeats.Skip(offset).Take(InsertBatchSize).ToArray();
            await _dbContext.Database.ExecuteSqlInterpolatedAsync(InsertBatch(batch), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<EventSeatSale?> GetSaleByTicketCodeAsync(string ticketCode, CancellationToken cancellationToken)
    {
        var ticket = await _dbContext.Tickets
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.TicketCode == ticketCode, cancellationToken);

        if (ticket is null)
        {
            return null;
        }

        var seat = await _dbContext.EventSeats
            .AsNoTracking()
            .FirstAsync(s => s.Id == ticket.EventSeatId, cancellationToken);
        return new EventSeatSale(seat, ticket);
    }

    private const int InsertBatchSize = 500;

    private static FormattableString InsertBatch(IReadOnlyList<EventSeat> seats)
    {
        var sql = new StringBuilder(
            "INSERT INTO event_seats (\"Id\", \"EventId\", \"VenueSeatId\", \"ZoneId\", \"Label\", \"Row\", \"Status\") VALUES ");
        var values = new List<object?>(seats.Count * 7);
        for (var index = 0; index < seats.Count; index++)
        {
            if (index > 0)
            {
                sql.Append(", ");
            }

            var firstParameter = values.Count;
            sql.Append('(')
                .Append('{').Append(firstParameter).Append("}, ")
                .Append('{').Append(firstParameter + 1).Append("}, ")
                .Append('{').Append(firstParameter + 2).Append("}, ")
                .Append('{').Append(firstParameter + 3).Append("}, ")
                .Append('{').Append(firstParameter + 4).Append("}, ")
                .Append('{').Append(firstParameter + 5).Append("}, ")
                .Append('{').Append(firstParameter + 6).Append("})");

            var seat = seats[index];
            values.Add(seat.Id);
            values.Add(seat.EventId);
            values.Add(seat.VenueSeatId);
            values.Add(seat.ZoneId);
            values.Add(seat.Label);
            values.Add(seat.Row);
            values.Add(seat.Status.ToString());
        }

        sql.Append(" ON CONFLICT (\"EventId\", \"VenueSeatId\") DO NOTHING");
        return FormattableStringFactory.Create(sql.ToString(), values.ToArray());
    }
}
