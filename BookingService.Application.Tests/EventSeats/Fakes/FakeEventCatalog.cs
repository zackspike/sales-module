using BookingService.Application.Abstractions;
using BookingService.Domain.Events;

namespace BookingService.Application.Tests.EventSeats.Fakes;

/// <summary>
/// Knows the events of the given ids, all on sale now; <see cref="With"/> adds or replaces one with its own
/// sales window.
/// </summary>
public sealed class FakeEventCatalog : IEventCatalog
{
    /// <summary>Zone of the events built by <see cref="WithSalesWindow"/>; the tests' seats use it.</summary>
    public const string DefaultZoneId = "zone_main";

    private readonly Dictionary<Guid, Event> _events;

    public FakeEventCatalog(params Guid[] eventIds)
    {
        _events = eventIds.ToDictionary(id => id, id => OnSale(id, DateTime.UtcNow));
    }

    public FakeEventCatalog(IEnumerable<Event> events)
    {
        _events = events.ToDictionary(@event => @event.Id);
    }

    public List<Guid> RequestedIds { get; } = [];

    public FakeEventCatalog With(Event @event)
    {
        _events[@event.Id] = @event;
        return this;
    }

    public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken)
    {
        RequestedIds.Add(eventId);
        return Task.FromResult(_events.ContainsKey(eventId));
    }

    public Task<Event?> FindAsync(Guid eventId, CancellationToken cancellationToken)
    {
        RequestedIds.Add(eventId);
        return Task.FromResult(_events.GetValueOrDefault(eventId));
    }

    public Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<Event>>(_events.Values.ToArray());

    /// <summary>An event whose sales window runs from <paramref name="salesStartAtUtc"/> to <paramref name="salesEndAtUtc"/>.</summary>
    public static Event WithSalesWindow(Guid eventId, DateTime salesStartAtUtc, DateTime salesEndAtUtc) =>
        new(
            eventId,
            1,
            "Rock Fest",
            "The Rockers",
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            1,
            salesEndAtUtc.AddHours(1),
            salesStartAtUtc,
            salesEndAtUtc,
            [new EventZone(DefaultZoneId, "General", 50_000)]);

    /// <summary>An event whose sales window opened a day before <paramref name="nowUtc"/> and closes a day after.</summary>
    public static Event OnSale(Guid eventId, DateTime nowUtc) =>
        WithSalesWindow(eventId, nowUtc.AddDays(-1), nowUtc.AddDays(1));
}
