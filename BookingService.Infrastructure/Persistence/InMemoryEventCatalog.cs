using System.Collections.Concurrent;
using BookingService.Application.Abstractions;
using BookingService.Domain.Events;

namespace BookingService.Infrastructure.Persistence;

/// <summary>
/// In-memory mock catalog of known events (SP-03 / APP-03).
/// Pre-seeded with the agreed test event from contract negotiations, whose sales window stays open for decades
/// so the in-memory fallback can always sell it.
/// </summary>
public class InMemoryEventCatalog : IEventCatalog
{
    private readonly ConcurrentDictionary<Guid, Event> _events = new();

    public static readonly Event DefaultEvent = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        1,
        "Rock Fest 2026",
        "The Rockers",
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        1,
        DateTime.Parse("2099-11-20T20:00:00Z", null, System.Globalization.DateTimeStyles.AdjustToUniversal),
        DateTime.Parse("2026-09-01T00:00:00Z", null, System.Globalization.DateTimeStyles.AdjustToUniversal),
        DateTime.Parse("2099-11-20T19:00:00Z", null, System.Globalization.DateTimeStyles.AdjustToUniversal),
        [new EventZone(InMemoryDefaultInventory.DefaultZoneId, "General", 50_000)]);

    public InMemoryEventCatalog()
    {
        _events.TryAdd(DefaultEvent.Id, DefaultEvent);
    }

    public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken) =>
        Task.FromResult(_events.ContainsKey(eventId));

    public Task<Event?> FindAsync(Guid eventId, CancellationToken cancellationToken) =>
        Task.FromResult(_events.GetValueOrDefault(eventId));

    public Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<Event>>(_events.Values.ToArray());
}
