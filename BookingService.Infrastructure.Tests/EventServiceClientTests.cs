using System.Net;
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

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_429_or_503_can_be_retried_after_its_Retry_After(HttpStatusCode status)
    {
        var eventService = new FakeEventService { FailWith = status, RetryAfter = 7 };

        var exception = await Assert.ThrowsAsync<EventServiceUnavailableException>(() => ReadAllAsync(eventService));

        Assert.Equal(TimeSpan.FromSeconds(7), exception.RetryAfter);
    }

    [Fact]
    public async Task A_503_without_Retry_After_can_be_retried()
    {
        var eventService = new FakeEventService { FailWith = HttpStatusCode.ServiceUnavailable };

        var exception = await Assert.ThrowsAsync<EventServiceUnavailableException>(() => ReadAllAsync(eventService));

        Assert.Null(exception.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_gateway_error_can_be_retried(HttpStatusCode status)
    {
        var eventService = new FakeEventService { FailWith = status };

        await Assert.ThrowsAsync<EventServiceUnavailableException>(() => ReadAllAsync(eventService));
    }

    [Fact]
    public async Task A_request_that_times_out_can_be_retried()
    {
        var eventService = new FakeEventService { Delay = TimeSpan.FromSeconds(5) };
        var httpClient = eventService.Client();
        httpClient.Timeout = TimeSpan.FromMilliseconds(100);

        await Assert.ThrowsAsync<EventServiceUnavailableException>(() => ReadAllAsync(eventService, httpClient));
    }

    [Fact]
    public async Task An_unreachable_EventService_can_be_retried()
    {
        var eventService = new FakeEventService { Unreachable = true };

        await Assert.ThrowsAsync<EventServiceUnavailableException>(() => ReadAllAsync(eventService));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Any_other_error_answer_is_not_to_be_retried(HttpStatusCode status)
    {
        var eventService = new FakeEventService { FailWith = status };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => ReadAllAsync(eventService));

        Assert.Equal(status, exception.StatusCode);
    }

    [Fact]
    public async Task Stopping_while_waiting_is_not_a_failure_of_EventService()
    {
        var eventService = new FakeEventService { Delay = TimeSpan.FromSeconds(5) };
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ReadAllAsync(eventService, cancellationToken: stopping.Token));
    }

    private static async Task<List<Domain.Events.Event>> ReadAllAsync(
        FakeEventService eventService,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        var client = new EventServiceClient(httpClient ?? eventService.Client(), NullLogger<EventServiceClient>.Instance);
        var events = new List<Domain.Events.Event>();
        await foreach (var @event in client.GetPublishedEventsAsync(cancellationToken))
        {
            events.Add(@event);
        }

        return events;
    }
}
