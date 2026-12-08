using BookingService.Domain.Purchases;
using BookingService.Domain.Tickets;
using BookingService.Domain.Venues;

namespace BookingService.Domain.EventSeats;

public class EventSeat
{
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string VenueSeatId { get; private set; } = string.Empty;
    public string ZoneId { get; private set; } = string.Empty;
    public string Label { get; private set; } = string.Empty;
    public string? Row { get; private set; }

    /// <summary>
    /// Sale status of the seat. Temporary reservations are not part of it.
    /// </summary>
    public EventSeatStatus Status { get; private set; }

    private EventSeat()
    {
    }

    /// <summary>
    /// Creates a new available event seat with the venue map label and optional row snapshot.
    /// </summary>
    public static EventSeat CreateAvailable(
        Guid eventId,
        string venueSeatId,
        string zoneId,
        string label,
        string? row = null)
    {
        VenueIdentifier.Validate(venueSeatId, nameof(venueSeatId));
        VenueIdentifier.Validate(zoneId, nameof(zoneId));
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (row is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(row);
        }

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
