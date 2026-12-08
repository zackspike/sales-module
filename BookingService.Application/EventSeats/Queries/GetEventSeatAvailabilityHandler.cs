using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Domain.Events;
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
    private readonly IVenueSeatCatalog _venueSeatCatalog;

    public GetEventSeatAvailabilityHandler(
        IEventSeatRepository eventSeatRepository,
        IEventCatalog eventCatalog,
        IEventSeatLockStore eventSeatLocks,
        IVenueSeatCatalog venueSeatCatalog)
    {
        _eventSeatRepository = eventSeatRepository;
        _eventCatalog = eventCatalog;
        _eventSeatLocks = eventSeatLocks;
        _venueSeatCatalog = venueSeatCatalog;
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

        var seatNumber = eventSeat.Label;
        var row = eventSeat.Row;
        if (seatNumber is null)
        {
            var venueSeat = await _venueSeatCatalog.GetByIdAsync(eventSeat.VenueSeatId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"Event seat {eventSeat.Id} references venue seat {eventSeat.VenueSeatId}, which is not in the catalog.");
            seatNumber = venueSeat.Label;
            row = venueSeat.Row;
        }

        var status = eventSeat.Status switch
        {
            EventSeatStatus.Sold => EventSeatAvailabilityStatus.Sold,
            _ => await _eventSeatLocks.GetHolderIdentifierAsync(eventSeat.Id, cancellationToken) is not null
                ? EventSeatAvailabilityStatus.Reserved
                : EventSeatAvailabilityStatus.Available
        };

        var zone = ZoneOf(@event, eventSeat.ZoneId);

        return new EventSeatAvailability(
            eventSeat.Id,
            seatNumber,
            status,
            row,
            eventSeat.ZoneId,
            zone?.Name,
            zone?.Price);
    }

    /// <summary>
    /// The event's priced zone that owns <paramref name="zoneId"/>, or null for a seat saved before the venue
    /// identifiers became strings (its id matches none of the event's zones).
    /// </summary>
    private static EventZone? ZoneOf(Event @event, string zoneId) =>
        @event.Zones.FirstOrDefault(zone => string.Equals(zone.VenueZoneId, zoneId, StringComparison.Ordinal));
}
