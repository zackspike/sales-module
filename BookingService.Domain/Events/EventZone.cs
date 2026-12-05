namespace BookingService.Domain.Events;

/// <summary>
/// A zone of the venue's seat map, priced for one event.
/// </summary>
/// <param name="VenueZoneId">The zone's id in the venue's seat map: a string, not a UUID.</param>
/// <param name="Price">Integer thousandths of a US dollar: <c>65500</c> is $65.50.</param>
public sealed record EventZone(string VenueZoneId, string Name, long Price);
