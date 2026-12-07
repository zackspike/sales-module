using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Domain.EventSeats;

namespace BookingService.Application.EventSeats.Queries;

/// <summary>
/// Handles listing all event seats of an event with their availability (SP-04 / APP-01). The seats and their
/// stored status are served from <see cref="IEventSeatsCache"/> when possible, and seats that are not sold but
/// currently locked by a fan are reported as <see cref="EventSeatAvailabilityStatus.Reserved"/>.
/// </summary>
public sealed class GetEventSeatsHandler
{
    private readonly IEventSeatRepository _eventSeatRepository;
    private readonly IEventCatalog _eventCatalog;
    private readonly IEventSeatLockStore _eventSeatLocks;
    private readonly IEventSeatsCache _eventSeatsCache;

    public GetEventSeatsHandler(
        IEventSeatRepository eventSeatRepository,
        IEventCatalog eventCatalog,
        IEventSeatsCache eventSeatsCache,
        IEventSeatLockStore eventSeatLockStore)
    {
        _eventSeatRepository = eventSeatRepository;
        _eventCatalog = eventCatalog;
        _eventSeatsCache = eventSeatsCache;
        _eventSeatLocks = eventSeatLockStore;
    }

    /// <summary>
    /// Returns all event seats of the event sorted by seat number, or null if the event does not exist.
    /// </summary>
    public async Task<IReadOnlyList<EventSeatAvailability>?> HandleAsync(
        GetEventSeatsQuery query,
        CancellationToken cancellationToken)
    {
        // Only existing events are cached, so a hit skips the event check too.
        var eventSeats = await _eventSeatsCache.GetAsync(query.EventId, cancellationToken);
        if (eventSeats is null)
        {
            if (await _eventCatalog.GetAsync(query.EventId, cancellationToken) is not { } @event)
            {
                return null;
            }

            var stored = await _eventSeatRepository.GetByEventAsync(query.EventId, cancellationToken);
            eventSeats = stored
                .Select(es => EventSeatAvailability.Of(es, @event, StoredStatusOf(es)))
                .OrderBy(es => es.SeatNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();
            await _eventSeatsCache.SetAsync(query.EventId, eventSeats, cancellationToken);
        }

        var reserved = await _eventSeatLocks.GetLockedEventSeatIdsAsync(
            eventSeats.Where(s => s.Status == EventSeatAvailabilityStatus.Available).Select(s => s.EventSeatId).ToList(),
            cancellationToken);

        return eventSeats
            .Select(s => reserved.Contains(s.EventSeatId) ? s with { Status = EventSeatAvailabilityStatus.Reserved } : s)
            .ToList();
    }

    private static EventSeatAvailabilityStatus StoredStatusOf(EventSeat seat) => seat.Status switch
    {
        EventSeatStatus.Sold => EventSeatAvailabilityStatus.Sold,
        _ => EventSeatAvailabilityStatus.Available
    };
}
