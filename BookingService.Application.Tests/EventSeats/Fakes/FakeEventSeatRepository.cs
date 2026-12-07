using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;

namespace BookingService.Application.Tests.EventSeats.Fakes;

public sealed class FakeEventSeatRepository(params EventSeat[] initialSeats) : IEventSeatRepository
{
    private readonly object _sync = new();
    private readonly List<EventSeat> _seats = initialSeats.ToList();
    private readonly List<EventSeatSale> _sales = [];
    private readonly Dictionary<Guid, EventInventorySnapshot> _inventorySnapshots = [];

    public int GetByEventCalls { get; private set; }

    public int GetByIdCalls { get; private set; }

    public List<Guid> RequestedIds { get; } = [];

    public Action<EventSeat?>? AfterSecondRead { get; set; }

    public bool ReturnNullAfterSecondRead { get; init; }

    public IReadOnlyCollection<EventSeat> Seats => _seats;

    public void SetInventorySnapshot(EventInventorySnapshot snapshot)
    {
        lock (_sync)
        {
            _inventorySnapshots[snapshot.EventId] = snapshot;
        }
    }

    public Task<EventInventorySnapshot?> GetInventorySnapshotAsync(Guid eventId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(_inventorySnapshots.GetValueOrDefault(eventId));
        }
    }

    public Task<bool> HasTicketsAsync(Guid eventId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(_sales.Any(sale => sale.Seat.EventId == eventId));
        }
    }

    public Task<bool> TryReplaceInventoryAsync(
        Event @event,
        EventInventorySnapshot? expectedSnapshot,
        IReadOnlyCollection<EventSeat> replacement,
        CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var currentSnapshot = _inventorySnapshots.GetValueOrDefault(@event.Id);
            var currentSeats = _seats.Where(seat => seat.EventId == @event.Id).ToArray();
            var hasTickets = _sales.Any(sale => sale.Seat.EventId == @event.Id);
            if (currentSnapshot != expectedSnapshot
                || !EventInventoryFactory.CanReplaceInventory(@event, currentSnapshot, currentSeats, hasTickets, DateTime.UtcNow))
            {
                return Task.FromResult(false);
            }

            _seats.RemoveAll(seat => seat.EventId == @event.Id);
            _seats.AddRange(replacement);
            _inventorySnapshots[@event.Id] = new(@event.Id, @event.VenueId, @event.VenueMapVersion);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyCollection<EventSeat>> GetByEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            GetByEventCalls++;
            return Task.FromResult<IReadOnlyCollection<EventSeat>>(
                _seats.Where(seat => seat.EventId == eventId).ToArray());
        }
    }

    public Task<EventSeat?> GetByIdAsync(Guid eventId, Guid eventSeatId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            GetByIdCalls++;
            RequestedIds.Add(eventSeatId);
            var seat = _seats.FirstOrDefault(candidate =>
                candidate.EventId == eventId && candidate.Id == eventSeatId);
            if (GetByIdCalls == 2)
            {
                AfterSecondRead?.Invoke(seat);
            }

            return Task.FromResult(ReturnNullAfterSecondRead && GetByIdCalls == 2 ? null : seat);
        }
    }

    public Task<EventSeatSale?> GetSaleByTicketCodeAsync(string ticketCode, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(_sales.FirstOrDefault(sale => sale.Ticket.TicketCode == ticketCode));
        }
    }

    /// <summary>Sells <paramref name="seat"/> through a purchase session holding it and stores the sale.</summary>
    public EventSeatSale AddSale(EventSeat seat)
    {
        lock (_sync)
        {
            var sale = new EventSeatSale(seat, seat.Sell(TestPurchases.Holding(seat), DateTime.UtcNow));
            _sales.Add(sale);
            return sale;
        }
    }
}
