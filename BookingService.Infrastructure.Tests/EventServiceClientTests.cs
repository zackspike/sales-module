using BookingService.Infrastructure.EventService;
using BookingService.Infrastructure.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public class EventServiceClientTests
{
    [Fact]
    public async Task Every_page_is_read_and_each_event_is_read_in_full_by_id()
    {
        var eventService = new FakeEventService { PageSize = 2 };
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            eventService.Add(id, EventJson.Event(id, 7));
        }

        var events = await ReadAllAsync(eventService);

        Assert.Equal(ids, events.Select(e => e.Id));
        Assert.All(events, e => Assert.Equal(7, e.Version));
        Assert.Equal(2, eventService.ListCalls);
        Assert.Equal(
            [
                $"/api/v1/events?page=1&per_page={EventServiceClient.PageSize}",
                $"/api/v1/events/{ids[0]}",
                $"/api/v1/events/{ids[1]}",
                $"/api/v1/events?page=2&per_page={EventServiceClient.PageSize}",
                $"/api/v1/events/{ids[2]}"
            ],
            eventService.Requests);
    }

    [Fact]
    public async Task No_published_events_read_one_empty_page()
    {
        var eventService = new FakeEventService();

        Assert.Empty(await ReadAllAsync(eventService));
        Assert.Equal(1, eventService.ListCalls);
    }

    [Fact]
    public async Task An_event_not_found_or_unreadable_is_skipped()
    {
        var eventService = new FakeEventService();
        var missing = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        var other = Guid.NewGuid();
        var kept = Guid.NewGuid();
        eventService.Add(missing, EventJson.Event(missing, 1));
        eventService.Missing.Add(missing);
        eventService.Add(unreadable, "not json");
        // Answered with another event than the one asked for.
        eventService.Add(other, EventJson.Event(Guid.NewGuid(), 1));
        eventService.Add(kept, EventJson.Event(kept, 1));

        var events = await ReadAllAsync(eventService);

        Assert.Equal([kept], events.Select(e => e.Id));
    }

    [Fact]
    public async Task An_unavailable_EventService_fails_the_load()
    {
        var eventService = new FakeEventService { Unavailable = true };

        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAllAsync(eventService));
    }

    private static async Task<List<Domain.Events.Event>> ReadAllAsync(FakeEventService eventService)
    {
        var client = new EventServiceClient(eventService.Client(), NullLogger<EventServiceClient>.Instance);
        var events = new List<Domain.Events.Event>();
        await foreach (var @event in client.GetPublishedEventsAsync(CancellationToken.None))
        {
            events.Add(@event);
        }

        return events;
    }
}
