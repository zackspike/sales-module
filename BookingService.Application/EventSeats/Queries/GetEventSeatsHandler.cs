using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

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
    private readonly IVenueSeatCatalog _venueSeatCatalog;

    public GetEventSeatsHandler(
        IEventSeatRepository eventSeatRepository,
        IEventCatalog eventCatalog,
        IEventSeatsCache eventSeatsCache,
        IEventSeatLockStore eventSeatLockStore,
        IVenueSeatCatalog venueSeatCatalog)
    {
        _eventSeatRepository = eventSeatRepository;
        _eventCatalog = eventCatalog;
        _eventSeatsCache = eventSeatsCache;
        _eventSeatLocks = eventSeatLockStore;
        _venueSeatCatalog = venueSeatCatalog;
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
            var @event = await _eventCatalog.FindAsync(query.EventId, cancellationToken);
            if (@event is null)
            {
                return null;
            }

            var stored = await _eventSeatRepository.GetByEventAsync(query.EventId, cancellationToken);

            var venueSeatIds = stored.Select(es => es.VenueSeatId).ToList();
            var venueSeats = (await _venueSeatCatalog.GetByIdsAsync(venueSeatIds, cancellationToken))
                .ToDictionary(vs => vs.Id);

            eventSeats = stored
                .Select(es =>
                {
                    var (seatNumber, row) = SeatOf(es, venueSeats);
                    var zone = ZoneOf(@event, es.ZoneId);
                    return new EventSeatAvailability(
                        es.Id,
                        seatNumber,
                        StoredStatusOf(es),
                        row,
                        es.ZoneId,
                        zone?.Name,
                        zone?.Price);
                })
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

    /// <summary>
    /// The seat's label and row. Seats built from the map carry both; seats saved before the venue
    /// identifiers became strings carry neither, so both come from the venue catalog.
    /// </summary>
    private static (string SeatNumber, string? Row) SeatOf(
        EventSeat seat,
        IReadOnlyDictionary<string, VenueSeat> venueSeats)
    {
        if (seat.Label is { } label)
        {
            return (label, seat.Row);
        }

        return venueSeats.TryGetValue(seat.VenueSeatId, out var venueSeat)
            ? (venueSeat.Label, venueSeat.Row)
            : throw new InvalidOperationException(
                $"Event seat {seat.Id} references venue seat {seat.VenueSeatId}, which is not in the catalog.");
    }

    /// <summary>
    /// The event's priced zone that owns <paramref name="zoneId"/>, or null for a seat saved before the venue
    /// identifiers became strings (its id matches none of the event's zones).
    /// </summary>
    private static EventZone? ZoneOf(Event @event, string zoneId) =>
        @event.Zones.FirstOrDefault(zone => string.Equals(zone.VenueZoneId, zoneId, StringComparison.Ordinal));
}
