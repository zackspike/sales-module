using BookingService.Domain.Events;

namespace BookingService.Application.Abstractions;

/// <summary>
/// Data from EventService. Read-only.
/// Used to reject requests for unknown events (404) and sales outside an event's sales window (409).
/// </summary>
public interface IEventCatalog
{
    /// <summary>
    /// Returns true if the event with the given id exists, false otherwise.
    /// </summary>
    Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the event with the given id, or null if it does not exist.
    /// </summary>
    Task<Event?> FindAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns all events available to the inventory builder.
    /// </summary>
    Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken);
}
