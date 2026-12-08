using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

public class PostgresEventCatalog : IEventCatalog
{
    private readonly BookingDbContext _dbContext;

    public PostgresEventCatalog(BookingDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken)
    {
        return _dbContext.Events.AnyAsync(e => e.Id == eventId, cancellationToken);
    }

    public Task<Event?> GetByIdAsync(Guid eventId, CancellationToken cancellationToken) =>
        _dbContext.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);

    public async Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken) =>
        await _dbContext.Events.AsNoTracking().ToListAsync(cancellationToken);
}
