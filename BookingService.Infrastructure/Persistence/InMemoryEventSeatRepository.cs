using BookingService.Application.Abstractions;
using BookingService.Domain.EventSeats;

namespace BookingService.Infrastructure.Persistence;

public sealed class InMemoryEventSeatRepository : IEventSeatRepository
{
    // Event seats grouped by event (eventId -> eventSeatId -> seat).
    private readonly Dictionary<Guid, Dictionary<Guid, EventSeat>> _seatsByEvent = new();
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
        var initialSeats = EventInventoryFactory.GenerateEventSeats(defaultEvent.Id, InMemoryVenueSeatCatalog.DefaultVenueSeats);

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

    // The in-memory fallback has no IPurchaseSaleRepository, so it never sells a seat or issues a ticket.
    public Task<EventSeatSale?> GetSaleByTicketCodeAsync(string ticketCode, CancellationToken cancellationToken) =>
        Task.FromResult<EventSeatSale?>(null);
}
