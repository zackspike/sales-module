using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;

namespace BookingService.Application.Abstractions;

/// <summary>
/// The seats of each event, built from the seat map the event pins (venue and map version).
/// </summary>
public interface IEventInventoryStore
{
    /// <summary>
    /// The stored events whose inventory was never built, or was built from another venue or map version than the
    /// one the event pins now.
    /// </summary>
    Task<IReadOnlyList<PendingEventInventory>> GetPendingAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the seats of <paramref name="event"/> with <paramref name="seats"/> and records the venue and map
    /// version they come from, all at once. Nothing changes if one of its current seats is sold.
    /// </summary>
    /// <returns>False if a seat of the event is sold, so its inventory was kept.</returns>
    Task<bool> ReplaceAsync(Event @event, IReadOnlyList<EventSeat> seats, CancellationToken cancellationToken);
}

/// <param name="HasInventory">True if the event already has an inventory, from another venue or map version.</param>
public sealed record PendingEventInventory(Event Event, bool HasInventory);
