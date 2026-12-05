using BookingService.Application.Abstractions;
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
}
