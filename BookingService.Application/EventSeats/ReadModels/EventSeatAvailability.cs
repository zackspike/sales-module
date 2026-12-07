using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;

namespace BookingService.Application.EventSeats.ReadModels;

/// <summary>
/// Current availability of one event seat (SP-04 / APP-02), with its zone and price.
/// </summary>
/// <param name="EventSeatId">Unique identifier of the event seat.</param>
/// <param name="SeatNumber">The seat's label in the venue's seat map (e.g., '12').</param>
/// <param name="Status">Whether the seat can be bought, is reserved by a fan or is sold.</param>
/// <param name="Row">The seat's row in the venue's seat map (e.g., 'A'); null when the map gives none.</param>
/// <param name="ZoneId">The seat's zone in the venue's seat map.</param>
/// <param name="ZoneName">The zone's name for this event; null if the event does not price the zone.</param>
/// <param name="Price">The zone's price for this event in integer thousandths of a US dollar (65500 is $65.50); null if the event does not price the zone.</param>
public sealed record EventSeatAvailability(
    Guid EventSeatId,
    string SeatNumber,
    EventSeatAvailabilityStatus Status,
    string? Row,
    string ZoneId,
    string? ZoneName,
    long? Price)
{
    /// <summary>The seat as a fan sees it, with the zone and price <paramref name="event"/> gives its zone.</summary>
    public static EventSeatAvailability Of(EventSeat seat, Event @event, EventSeatAvailabilityStatus status)
    {
        var zone = @event.Zones.FirstOrDefault(zone => zone.VenueZoneId == seat.ZoneId);
        return new(seat.Id, seat.Label, status, seat.Row, seat.ZoneId, zone?.Name, zone?.Price);
    }
}

/// <summary>
/// Availability as seen by a fan: the domain <see cref="EventSeatStatus"/>
/// combined with the seat lock.
/// </summary>
public enum EventSeatAvailabilityStatus
{
    /// <summary>The seat is not sold and nobody holds its lock.</summary>
    Available,

    /// <summary>The seat is not sold but a fan holds its lock.</summary>
    Reserved,

    /// <summary>The seat is sold.</summary>
    Sold
}
