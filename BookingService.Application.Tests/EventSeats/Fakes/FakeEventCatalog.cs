using BookingService.Application.Abstractions;
using BookingService.Domain.Events;

namespace BookingService.Application.Tests.EventSeats.Fakes;

/// <summary>Events with the given ids, each pricing <see cref="Zone"/> and on sale now.</summary>
public sealed class FakeEventCatalog(params Guid[] eventIds) : IEventCatalog
{
    public static readonly EventZone Zone = new("floor", "Floor", 65_000);

    /// <summary>The known events; a test may replace one, e.g. to move its sales window.</summary>
    public Dictionary<Guid, Event> Events { get; } = eventIds.Distinct().ToDictionary(id => id, EventOf);

    public List<Guid> RequestedIds { get; } = [];

    public Task<Event?> GetAsync(Guid eventId, CancellationToken cancellationToken)
    {
        RequestedIds.Add(eventId);
        return Task.FromResult(Events.GetValueOrDefault(eventId));
    }

    public static Event EventOf(Guid eventId) => new(
        eventId,
        1,
        "Test Event",
        "Test Artist",
        Guid.Parse("33333333-3333-3333-3333-333333333333"),
        1,
        DateTime.UtcNow.AddDays(30),
        DateTime.UtcNow.AddDays(-1),
        DateTime.UtcNow.AddDays(29),
        [Zone]);
}
