namespace BookingService.Infrastructure.VenueService;

/// <summary>
/// <c>VenueService</c> configuration section. Without <see cref="BaseUrl"/> no inventory is built from VenueService.
/// </summary>
public sealed class VenueServiceOptions
{
    /// <summary>Base URL of VenueService; <c>venues/{id}/map</c> is resolved relative to it.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>How often the events still lacking an inventory are retried; a new event is built at once.</summary>
    public TimeSpan SyncInterval { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// <c>Auth</c> configuration section: the partner account Booking logs in with to read VenueService's seat maps.
/// The account is created with an invitation from Auth's staff; Booking only uses it.
/// </summary>
public sealed class AuthOptions
{
    public string? BaseUrl { get; init; }

    public string? Username { get; init; }

    public string? Password { get; init; }
}
