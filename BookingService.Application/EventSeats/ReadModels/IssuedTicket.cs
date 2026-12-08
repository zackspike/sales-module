using BookingService.Application.Abstractions;

namespace BookingService.Application.EventSeats.ReadModels;

/// <summary>
/// The ticket issued when an event seat is sold, together with the seat it grants.
/// Returned by the purchase use case instead of the domain <see cref="Domain.Tickets.Ticket"/> entity.
/// </summary>
/// <param name="EventSeatId">Unique identifier of the sold event seat.</param>
/// <param name="EventId">Unique identifier of the event.</param>
/// <param name="SeatNumber">Venue seat label (e.g., 'A-1' or, for map seats, just '12').</param>
/// <param name="Row">Row label of the seat (e.g., 'A'); null for a seat outside a row.</param>
/// <param name="HolderName">Full name of the ticket holder.</param>
/// <param name="HolderEmail">Email of the ticket holder.</param>
/// <param name="TicketCode">Unique ticket validation code (format: 'TK-{GUID:N}').</param>
/// <param name="SoldAtUtc">UTC time when the seat was sold.</param>
public sealed record IssuedTicket(
    Guid EventSeatId,
    Guid EventId,
    string SeatNumber,
    string? Row,
    string HolderName,
    string HolderEmail,
    string TicketCode,
    DateTime SoldAtUtc)
{
    public static IssuedTicket From(EventSeatSale sale, string seatNumber, string? row) => new(
        sale.Seat.Id,
        sale.Seat.EventId,
        seatNumber,
        row,
        sale.Ticket.HolderName,
        sale.Ticket.HolderEmail,
        sale.Ticket.TicketCode,
        sale.Ticket.SoldAtUtc);
}
