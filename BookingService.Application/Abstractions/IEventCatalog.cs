using BookingService.Domain.Events;

namespace BookingService.Application.Abstractions;

/// <summary>
/// Data from EventService (Booking's replica of it). Read-only.
/// Used to reject requests for unknown events (404) and to read their zones and sales window.
/// </summary>
public interface IEventCatalog
{
    /// <summary>
    /// Returns the event with the given id, or null if it does not exist.
    /// </summary>
    Task<Event?> GetAsync(Guid eventId, CancellationToken cancellationToken);
}
