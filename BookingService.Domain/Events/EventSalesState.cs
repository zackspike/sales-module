namespace BookingService.Domain.Events;

/// <summary>
/// Where the clock stands against an event's sales window.
/// </summary>
public enum EventSalesState
{
    /// <summary>Before <see cref="Event.SalesStartAtUtc"/>.</summary>
    NotOpen,

    /// <summary>From <see cref="Event.SalesStartAtUtc"/> until just before <see cref="Event.SalesEndAtUtc"/>.</summary>
    Open,

    /// <summary>From <see cref="Event.SalesEndAtUtc"/> on.</summary>
    Closed
}
