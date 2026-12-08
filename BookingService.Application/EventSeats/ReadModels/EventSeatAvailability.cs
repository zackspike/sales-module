namespace BookingService.Application.EventSeats.ReadModels;

/// <summary>
/// Current availability of one event seat (SP-04 / APP-02).
/// </summary>
/// <param name="EventSeatId">Unique identifier of the event seat.</param>
/// <param name="SeatNumber">Venue seat label (e.g., 'A-1' or, for map seats, just '12').</param>
/// <param name="Status">Whether the seat can be bought, is reserved by a fan or is sold.</param>
/// <param name="Row">
/// Row label of the seat (e.g., 'A'); null for a seat outside a row, or for a seat saved before the venue
/// identifiers became strings. The label stays bare, so the client joins <paramref name="Row"/> and
/// <paramref name="SeatNumber"/> when it needs to show them together.
/// </param>
/// <param name="ZoneId">The seat's zone id in the venue's seat map (a string, not a UUID).</param>
/// <param name="ZoneName">
/// Name of the event's priced zone that owns <paramref name="ZoneId"/>, or null for a seat saved before the
/// venue identifiers became strings (its id does not match any of the event's zones).
/// </param>
/// <param name="Price">
/// Price of that zone in integer thousandths of a US dollar (<c>65500</c> is $65.50), or null when the zone
/// cannot be resolved.
/// </param>
public sealed record EventSeatAvailability(
    Guid EventSeatId,
    string SeatNumber,
    EventSeatAvailabilityStatus Status,
    string? Row,
    string ZoneId,
    string? ZoneName,
    long? Price);

/// <summary>
/// Availability as seen by a fan: the domain <see cref="Domain.EventSeats.EventSeatStatus"/>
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
