using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Tickets;

namespace BookingService.Application.Abstractions;

/// <summary>
/// Durable store of the event seats of each event and of the tickets issued when they are sold.
/// Sales are written by <see cref="IPurchaseSaleRepository"/>.
/// </summary>
public interface IEventSeatRepository
{
    /// <summary>
    /// Returns all event seats of event <paramref name="eventId"/>; empty if the event has none.
    /// </summary>
    Task<IReadOnlyCollection<EventSeat>> GetByEventAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns event seat <paramref name="eventSeatId"/> only if it belongs to event <paramref name="eventId"/>.
    /// </summary>
    Task<EventSeat?> GetByIdAsync(Guid eventId, Guid eventSeatId, CancellationToken cancellationToken);

    /// <summary>Returns the venue map version from which this event's inventory was built, or null if unmarked.</summary>
    Task<EventInventorySnapshot?> GetInventorySnapshotAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>True when any event seat has an issued ticket.</summary>
    Task<bool> HasTicketsAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically replaces the inventory and source marker if the event/version and safety rules still match.
    /// Returns false if another writer changed the event or inventory while it was being built.
    /// </summary>
    Task<bool> TryReplaceInventoryAsync(
        Event @event,
        EventInventorySnapshot? expectedSnapshot,
        IReadOnlyCollection<EventSeat> replacement,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns the sale whose ticket has code <paramref name="ticketCode"/>, or null if no ticket has it.
    /// </summary>
    Task<EventSeatSale?> GetSaleByTicketCodeAsync(string ticketCode, CancellationToken cancellationToken);
}

/// <summary>
/// A sold event seat together with the ticket issued for it.
/// </summary>
public sealed record EventSeatSale(EventSeat Seat, Ticket Ticket);
