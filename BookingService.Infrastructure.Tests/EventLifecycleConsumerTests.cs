using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using BookingService.Domain.Events;
using BookingService.Infrastructure.EventService;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.Tests.Support;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// EventService's <c>events.lifecycle</c> through a real broker into the PostgreSQL events table. Each test has its
/// own one-partition topic, so a last message of another event marks that every earlier one was handled.
/// Requires Docker (PostgreSQL and Kafka containers).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class EventLifecycleConsumerTests : IClassFixture<KafkaFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly KafkaFixture _kafka;
    private readonly FakeEventService _eventService = new();
    private readonly List<Guid> _eventIds = [];
    private readonly string _topic = $"events.lifecycle.{Guid.NewGuid():N}";
    private readonly string _group = $"booking-test-{Guid.NewGuid():N}";
    private readonly ServiceProvider _services;

    public EventLifecycleConsumerTests(PostgresFixture postgres, KafkaFixture kafka)
    {
        _options = postgres.Options;
        _kafka = kafka;
        _services = new ServiceCollection()
            .AddScoped(_ => new BookingDbContext(_options))
            .AddScoped<PostgresEventReplica>()
            .AddScoped(_ => new EventServiceClient(_eventService.Client(), NullLogger<EventServiceClient>.Instance))
            .BuildServiceProvider();
    }

    public Task InitializeAsync() => _kafka.CreateTopicAsync(_topic, partitions: 1);

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await using var db = new BookingDbContext(_options);
        await db.Events.Where(e => _eventIds.Contains(e.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task A_message_creates_or_updates_the_event_and_a_repeated_or_older_version_changes_nothing()
    {
        var eventId = NewEventId();
        var marker = NewEventId();
        await ProduceAsync(
            (eventId, EventJson.Message(eventId, 1, "Version 1", type: "EventPublished")),
            (eventId, EventJson.Message(eventId, 2, "Version 2"))
        );

        await using (var consumer = await StartAsync())
        {
            var created = await WaitForEventAsync(eventId, version: 2);
            Assert.Equal("Version 2", created.Name);
            Assert.Equal("Fuerza Regida", created.Artist);
            Assert.Equal(2, created.VenueMapVersion);
            Assert.Equal(new DateTime(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc), created.SalesStartAtUtc);
            Assert.Equal(
                [new EventZone("z-pit", "Pit", 65000), new EventZone("z-gen", "General", 30500)],
                created.Zones);

            // At least once: the same version again, then an older one.
            await ProduceAsync(
                (eventId, EventJson.Message(eventId, 2, "Repeated version 2")),
                (eventId, EventJson.Message(eventId, 1, "Older version 1")),
                (marker, EventJson.Message(marker, 1)));
            await WaitForEventAsync(marker, version: 1);
        }

        var stored = await FindEventAsync(eventId);
        Assert.Equal(2, stored!.Version);
        Assert.Equal("Version 2", stored.Name);
    }

    [Fact]
    public async Task A_message_that_cannot_be_read_is_skipped_and_the_next_one_is_applied()
    {
        var eventId = NewEventId();
        await ProduceAsync(
            (eventId, "not json"),
            (eventId, EventJson.Envelope(eventId, 1, """{ "id": "%ID%", "version": 1 }""".Replace("%ID%", eventId.ToString()))),
            (eventId, EventJson.Message(eventId, 1, "Readable")));

        await using var consumer = await StartAsync();

        Assert.Equal("Readable", (await WaitForEventAsync(eventId, version: 1)).Name);
    }

    [Fact]
    public async Task The_first_start_loads_the_published_events_before_consuming_and_a_later_start_does_not()
    {
        var loaded = NewEventId();
        var marker = NewEventId();
        _eventService.Add(loaded, EventJson.Event(loaded, 5, "Loaded from EventService"));
        await ProduceAsync(
            // Already applied by the load: dropped.
            (loaded, EventJson.Message(loaded, 3, "Older, still in the topic")),
            (marker, EventJson.Message(marker, 1)));

        await using (var consumer = await StartAsync())
        {
            await WaitForEventAsync(marker, version: 1);
        }

        var stored = await FindEventAsync(loaded);
        Assert.Equal(5, stored!.Version);
        Assert.Equal("Loaded from EventService", stored.Name);
        Assert.Equal(1, _eventService.ListCalls);

        // The group committed its offsets when it stopped: the next start only reads new messages.
        var next = NewEventId();
        await ProduceAsync((next, EventJson.Message(next, 1)));
        await using (var consumer = await StartAsync())
        {
            await WaitForEventAsync(next, version: 1);
        }

        Assert.Equal(1, _eventService.ListCalls);
    }

    [Fact]
    public async Task While_EventService_is_unavailable_nothing_is_consumed_and_the_load_is_retried()
    {
        var eventId = NewEventId();
        _eventService.FailWith = HttpStatusCode.ServiceUnavailable;
        await ProduceAsync((eventId, EventJson.Message(eventId, 1)));

        await using var consumer = await StartAsync();
        var deadline = DateTime.UtcNow + Timeout;
        while (_eventService.ListCalls < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.True(_eventService.ListCalls >= 3, "The consumer should keep retrying the load.");
        Assert.Null(await FindEventAsync(eventId));

        _eventService.FailWith = null;
        await WaitForEventAsync(eventId, version: 1);
    }

    [Fact]
    public async Task The_load_is_not_retried_before_EventService_s_Retry_After()
    {
        var eventId = NewEventId();
        _eventService.FailWith = HttpStatusCode.ServiceUnavailable;
        _eventService.RetryAfter = 1;
        await ProduceAsync((eventId, EventJson.Message(eventId, 1)));

        // The consumer's own backoff starts at 100 ms; EventService asks for 1 s.
        await using var consumer = await StartAsync();
        var deadline = DateTime.UtcNow + Timeout;
        while (_eventService.ListCalls < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        _eventService.FailWith = null;
        await WaitForEventAsync(eventId, version: 1);

        var calls = _eventService.ListCallTimes;
        Assert.True(calls[1] - calls[0] >= TimeSpan.FromMilliseconds(950), $"Retried after {calls[1] - calls[0]}.");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task An_answer_to_the_load_that_cannot_be_retried_stops_the_consumer(HttpStatusCode status)
    {
        var eventId = NewEventId();
        _eventService.FailWith = status;
        await ProduceAsync((eventId, EventJson.Message(eventId, 1)));

        await using var consumer = await StartAsync();
        await consumer.Task.WaitAsync(Timeout);

        // Given the chance, a running consumer would retry and then apply the message.
        _eventService.FailWith = null;
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _eventService.ListCalls);
        Assert.Null(await FindEventAsync(eventId));
    }

    [Fact]
    public async Task A_message_is_handled_in_its_producer_s_trace_or_in_a_new_one_without_traceparent()
    {
        var traced = NewEventId();
        var untraced = NewEventId();
        var producer = new ActivityContext(
            ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == OutboxTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue
        };
        ActivitySource.AddActivityListener(listener);

        var traceParent = $"00-{producer.TraceId}-{producer.SpanId}-01";
        await ProduceAsync(
            new Headers { { "traceparent", Encoding.UTF8.GetBytes(traceParent) } },
            (traced, EventJson.Message(traced, 1)));
        await ProduceAsync((untraced, EventJson.Message(untraced, 1)));

        await using var consumer = await StartAsync();
        await WaitForEventAsync(traced, version: 1);
        await WaitForEventAsync(untraced, version: 1);

        // Other tests run their own topics through the same source.
        List<Activity> ours = [];
        var deadline = DateTime.UtcNow + Timeout;
        while (ours.Count < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
            ours = spans.Where(span => (string?)span.GetTagItem("messaging.destination.name") == _topic).ToList();
        }

        Assert.Equal(2, ours.Count);
        Assert.All(ours, span =>
        {
            Assert.Equal(ActivityKind.Consumer, span.Kind);
            Assert.Equal($"{_topic} process", span.DisplayName);
            Assert.Equal("kafka", span.GetTagItem("messaging.system"));
            Assert.Equal(_group, span.GetTagItem("messaging.consumer.group.name"));
        });
        var joined = Assert.Single(ours, span => span.TraceId == producer.TraceId);
        Assert.Equal(producer.SpanId, joined.ParentSpanId);
        var root = Assert.Single(ours, span => span.TraceId != producer.TraceId);
        Assert.Equal(default, root.ParentSpanId);
    }

    [Fact]
    public async Task A_null_or_malformed_trace_header_does_not_stop_the_message()
    {
        var nullHeader = NewEventId();
        var malformed = NewEventId();
        // Kafka keeps a null header value apart from an empty one.
        await ProduceAsync(
            new Headers { { "traceparent", null }, { "tracestate", null } },
            (nullHeader, EventJson.Message(nullHeader, 1)));
        await ProduceAsync(
            new Headers { { "traceparent", Encoding.UTF8.GetBytes("not-a-traceparent") } },
            (malformed, EventJson.Message(malformed, 1)));

        await using var consumer = await StartAsync();

        await WaitForEventAsync(nullHeader, version: 1);
        await WaitForEventAsync(malformed, version: 1);
    }

    private Guid NewEventId()
    {
        var id = Guid.NewGuid();
        _eventIds.Add(id);
        return id;
    }

    private async Task<RunningConsumer> StartAsync()
    {
        var consumer = new EventLifecycleConsumer(
            _kafka.BootstrapServers,
            new EventLifecycleOptions { Topic = _topic, GroupId = _group, RetryDelay = TimeSpan.FromMilliseconds(100) },
            _services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<EventLifecycleConsumer>.Instance);
        await consumer.StartAsync(CancellationToken.None);
        return new RunningConsumer(consumer);
    }

    private Task ProduceAsync(params (Guid Key, string Value)[] messages) => ProduceAsync(null, messages);

    private async Task ProduceAsync(Headers? headers, params (Guid Key, string Value)[] messages)
    {
        using var producer = new ProducerBuilder<string, byte[]>(
            new ProducerConfig { BootstrapServers = _kafka.BootstrapServers, Acks = Acks.All }).Build();
        foreach (var (key, value) in messages)
        {
            await producer.ProduceAsync(
                _topic,
                new Message<string, byte[]> { Key = key.ToString(), Value = Encoding.UTF8.GetBytes(value), Headers = headers });
        }
    }

    private async Task<Event> WaitForEventAsync(Guid eventId, long version)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await FindEventAsync(eventId) is { } @event && @event.Version >= version)
            {
                return @event;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Event {eventId} did not reach version {version} within {Timeout}.");
    }

    private async Task<Event?> FindEventAsync(Guid eventId)
    {
        await using var db = new BookingDbContext(_options);
        return await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == eventId);
    }

    /// <summary>Stops the consumer, which commits its offsets, and checks that its loop ended cleanly.</summary>
    private sealed class RunningConsumer(EventLifecycleConsumer consumer) : IAsyncDisposable
    {
        /// <summary>The consumer's loop; it ends on its own only when the consumer stops for good.</summary>
        public Task Task => consumer.ExecuteTask!;

        public async ValueTask DisposeAsync()
        {
            await consumer.StopAsync(CancellationToken.None);
            Assert.True(consumer.ExecuteTask!.IsCompletedSuccessfully);
            consumer.Dispose();
        }
    }
}
