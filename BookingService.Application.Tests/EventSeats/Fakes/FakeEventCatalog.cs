using BookingService.Application.Abstractions;
using BookingService.Domain.Events;

namespace BookingService.Application.Tests.EventSeats.Fakes;

public sealed class FakeEventCatalog : IEventCatalog
{
    private readonly Dictionary<Guid, Event> _events;

    public FakeEventCatalog(params Guid[] eventIds)
        : this(eventIds.Select(DefaultEvent))
    {
    }

    public FakeEventCatalog(IEnumerable<Event> events)
    {
        _events = events.ToDictionary(@event => @event.Id);
    }

    public List<Guid> RequestedIds { get; } = [];

    public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken)
    {
        RequestedIds.Add(eventId);
        return Task.FromResult(_events.ContainsKey(eventId));
    }

    public Task<Event?> GetByIdAsync(Guid eventId, CancellationToken cancellationToken)
    {
        RequestedIds.Add(eventId);
        return Task.FromResult(_events.GetValueOrDefault(eventId));
    }

    public Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<Event>>(_events.Values.ToArray());

    private static Event DefaultEvent(Guid eventId) => new(
        eventId,
        1,
        "Event",
        "Artist",
        Guid.Empty,
        1,
        DateTime.UtcNow.AddDays(30),
        DateTime.UtcNow.AddDays(1),
        DateTime.UtcNow.AddDays(31),
        []);
}
