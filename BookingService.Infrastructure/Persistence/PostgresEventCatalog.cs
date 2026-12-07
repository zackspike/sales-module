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

    public Task<Event?> GetAsync(Guid eventId, CancellationToken cancellationToken) =>
        _dbContext.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
}
