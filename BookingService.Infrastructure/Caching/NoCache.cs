using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.ReadModels;

namespace BookingService.Infrastructure.Caching;

/// <summary>
/// Null Object pattern implementation used when Redis is not configured: every lookup misses,
/// so handlers fall back to the durable repository as the source of truth for availability.
/// </summary>
public sealed class NoCache : IEventSeatsCache
{
    public Task<IReadOnlyList<EventSeatAvailability>?> GetAsync(
        Guid eventId,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EventSeatAvailability>?>(null);

    public Task SetAsync(
        Guid eventId,
        IReadOnlyList<EventSeatAvailability> seats,
        CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public Task InvalidateAsync(Guid eventId, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
