using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;

namespace BookingService.Infrastructure.Persistence;

public sealed class InMemoryEventSeatRepository : IEventSeatRepository
{
    // Event seats grouped by event (eventId -> eventSeatId -> seat).
    private readonly Dictionary<Guid, Dictionary<Guid, EventSeat>> _seatsByEvent = new();
    private readonly Dictionary<Guid, EventInventorySnapshot> _snapshotsByEvent = new();
    private readonly Lock _lock = new();

    public InMemoryEventSeatRepository(bool seedDefaultInventory = false)
    {
        if (seedDefaultInventory)
        {
            SeedDefaultInventory();
        }
    }

    private void SeedDefaultInventory()
    {
        var defaultEvent = InMemoryEventCatalog.DefaultEvent;
        var initialSeats = EventInventoryFactory.GenerateEventSeats(defaultEvent, InMemoryDefaultInventory.MapFor(defaultEvent));

        lock (_lock)
        {
            foreach (var seat in initialSeats)
            {
                if (!_seatsByEvent.TryGetValue(seat.EventId, out var eventSeats))
                {
                    eventSeats = new Dictionary<Guid, EventSeat>();
                    _seatsByEvent[seat.EventId] = eventSeats;
                }

                eventSeats[seat.Id] = seat;
            }
        }
    }

    public Task<IReadOnlyCollection<EventSeat>> GetByEventAsync(
        Guid eventId,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyCollection<EventSeat>>(
                _seatsByEvent.TryGetValue(eventId, out var eventSeats)
                    ? eventSeats.Values.ToList()
                    : []);
        }
    }

    public Task<EventSeat?> GetByIdAsync(
        Guid eventId,
        Guid eventSeatId,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _seatsByEvent.TryGetValue(eventId, out var eventSeats)
                    && eventSeats.TryGetValue(eventSeatId, out var eventSeat)
                        ? eventSeat
                        : null);
        }
    }

    public Task<EventInventorySnapshot?> GetInventorySnapshotAsync(Guid eventId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_snapshotsByEvent.GetValueOrDefault(eventId));
        }
    }

    public Task<bool> HasTicketsAsync(Guid eventId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<bool> TryReplaceInventoryAsync(
        Event @event,
        EventInventorySnapshot? expectedSnapshot,
        IReadOnlyCollection<EventSeat> replacement,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var currentSnapshot = _snapshotsByEvent.GetValueOrDefault(@event.Id);
            var currentSeats = _seatsByEvent.TryGetValue(@event.Id, out var existing)
                ? existing.Values.ToArray()
                : [];
            if (currentSnapshot != expectedSnapshot
                || !EventInventoryFactory.CanReplaceInventory(@event, currentSnapshot, currentSeats, false, DateTime.UtcNow))
            {
                return Task.FromResult(false);
            }

            _seatsByEvent[@event.Id] = replacement.ToDictionary(seat => seat.Id);
            _snapshotsByEvent[@event.Id] = new(@event.Id, @event.VenueId, @event.VenueMapVersion);
            return Task.FromResult(true);
        }
    }

    // The in-memory fallback has no IPurchaseSaleRepository, so it never sells a seat or issues a ticket.
    public Task<EventSeatSale?> GetSaleByTicketCodeAsync(string ticketCode, CancellationToken cancellationToken) =>
        Task.FromResult<EventSeatSale?>(null);
}
