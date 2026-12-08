using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Domain.EventSeats;

namespace BookingService.Application.EventSeats.Queries;

/// <summary>
/// Handles getting the availability of a specific event seat (SP-04 / APP-02).
/// The status is <c>Sold</c> or <c>Available</c> as stored in the repository, or
/// <see cref="EventSeatAvailabilityStatus.Reserved"/> when an available seat is locked by a fan.
/// </summary>
public sealed class GetEventSeatAvailabilityHandler
{
    private readonly IEventSeatRepository _eventSeatRepository;
    private readonly IEventCatalog _eventCatalog;
    private readonly IEventSeatLockStore _eventSeatLocks;

    public GetEventSeatAvailabilityHandler(
        IEventSeatRepository eventSeatRepository,
        IEventCatalog eventCatalog,
        IEventSeatLockStore eventSeatLocks)
    {
        _eventSeatRepository = eventSeatRepository;
        _eventCatalog = eventCatalog;
        _eventSeatLocks = eventSeatLocks;
    }

    /// <summary>
    /// Returns the availability information for the seat, or null if the event or event seat is not found.
    /// </summary>
    public async Task<EventSeatAvailability?> HandleAsync(
        GetEventSeatAvailabilityQuery query,
        CancellationToken cancellationToken)
    {
        var @event = await _eventCatalog.FindAsync(query.EventId, cancellationToken);
        if (@event is null)
        {
            return null;
        }

        var eventSeat = await _eventSeatRepository.GetByIdAsync(query.EventId, query.EventSeatId, cancellationToken);
        if (eventSeat is null)
        {
            return null;
        }

        var status = eventSeat.Status switch
        {
            EventSeatStatus.Sold => EventSeatAvailabilityStatus.Sold,
            _ => await _eventSeatLocks.GetHolderIdentifierAsync(eventSeat.Id, cancellationToken) is not null
                ? EventSeatAvailabilityStatus.Reserved
                : EventSeatAvailabilityStatus.Available
        };

        var zone = @event.ZoneOf(eventSeat.ZoneId);

        return new EventSeatAvailability(
            eventSeat.Id,
            eventSeat.Label,
            status,
            eventSeat.Row,
            eventSeat.ZoneId,
            zone?.Name,
            zone?.Price);
    }
}
