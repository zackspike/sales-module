using BookingService.Domain.Purchases;
using BookingService.Domain.Tickets;

namespace BookingService.Domain.EventSeats;

public class EventSeat
{
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string VenueSeatId { get; private set; } = null!; // The seat's id in the venue's seat map. Value owned by VenueService.
    public string ZoneId { get; private set; } = null!; // The seat's zone id in the venue's seat map. Value owned by VenueService.

    /// <summary>
    /// The seat's label in the pinned seat map, e.g. "12". Kept with the seat because a map version never changes.
    /// </summary>
    public string Label { get; private set; } = null!;

    /// <summary>
    /// The seat's row in the pinned seat map, e.g. "A"; null when the map gives none.
    /// </summary>
    public string? Row { get; private set; }

    /// <summary>
    /// Sale status of the seat. Temporary reservations are not part of it.
    /// </summary>
    public EventSeatStatus Status { get; private set; }

    // Only CreateAvailable (and EF Core, through reflection) can build an event seat.
    private EventSeat()
    {
    }

    /// <summary>
    /// Creates a new available event seat for the given event from a seat of the venue's seat map.
    /// </summary>
    /// <exception cref="ArgumentException">The venue seat id, zone id or label is blank.</exception>
    public static EventSeat CreateAvailable(Guid eventId, string venueSeatId, string zoneId, string label, string? row)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(venueSeatId);
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneId);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        return new EventSeat
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            VenueSeatId = venueSeatId,
            ZoneId = zoneId,
            Label = label,
            Row = row,
            Status = EventSeatStatus.Available
        };
    }

    /// <summary>
    /// Sells this seat to the buyer of the purchase, whose name and email go on the ticket.
    /// A seat can only be sold once, and only to an unexpired purchase that holds it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The purchase does not hold this seat.</exception>
    /// <exception cref="PurchaseExpiredException">The purchase expired: its seat locks are gone.</exception>
    /// <exception cref="EventSeatAlreadySoldException"></exception>
    public Ticket Sell(PurchaseSession purchase, DateTime soldAtUtc)
    {
        if (!purchase.HeldEventSeatIds.Contains(Id))
        {
            throw new InvalidOperationException($"Purchase session {purchase.Id} does not hold event seat {Id}.");
        }

        if (purchase.IsExpired(soldAtUtc))
        {
            throw new PurchaseExpiredException(purchase.Id);
        }

        if (Status == EventSeatStatus.Sold)
        {
            throw new EventSeatAlreadySoldException(Id);
        }

        Status = EventSeatStatus.Sold;

        return Ticket.Issue(Id, purchase.Name, purchase.Email, soldAtUtc);
    }
}
