using System.Diagnostics;
using System.Text;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Tests.Support;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// <see cref="KafkaOutboxPublisher"/> against fake producers: what it sends and how it reacts to broker errors.
/// No Docker needed.
/// </summary>
public class KafkaOutboxPublisherUnitTests
{
    private readonly List<FakeProducer> _producers = [];

    [Fact]
    public async Task The_message_goes_to_its_topic_with_its_key_headers_and_envelope_and_no_preset_timestamp()
    {
        using var publisher = Publisher(new KafkaOptions { TopicPrefix = "custom." });
        var message = Message(partitionKey: "event-7");

        await publisher.PublishAsync(message, CancellationToken.None);

        var (topic, sent) = Assert.Single(_producers.Single().Produced);
        Assert.Equal("custom.ticketSold", topic);
        Assert.Equal("event-7", sent.Key);
        Assert.Equal(OutboxEnvelope.Serialize(message), sent.Value);
        Assert.Equal(message.Id.ToString(), Header(sent, "messageId"));
        Assert.Equal("ticketSold", Header(sent, "type"));
        Assert.Equal("application/json", Header(sent, "content-type"));

        // Kafka stamps it when it is published: retention must not count from when the sale happened.
        Assert.Equal(default, sent.Timestamp);
    }

    [Fact]
    public async Task A_message_with_stored_trace_context_is_published_in_the_same_trace()
    {
        using var listener = ListenToOutbox();
        using var publisher = Publisher();
        const string traceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
        const string traceState = "vendor=value";
        var message = Message(partitionKey: "event-7", traceParent: traceParent, traceState: traceState);
        Activity? producer = null;
        _producers[0].OnProduce = _ => producer = Activity.Current;

        await publisher.PublishAsync(message, CancellationToken.None);

        Assert.NotNull(producer);
        Assert.Equal(ActivityKind.Producer, producer.Kind);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", producer.TraceId.ToHexString());
        Assert.Equal("00f067aa0ba902b7", producer.ParentSpanId.ToHexString());
        Assert.Equal("kafka", producer.GetTagItem("messaging.system"));
        Assert.Equal("booking.ticketSold", producer.GetTagItem("messaging.destination.name"));
        Assert.Equal("send", producer.GetTagItem("messaging.operation.type"));
        Assert.Equal(message.Id.ToString(), producer.GetTagItem("messaging.message.id"));

        var (_, sent) = Assert.Single(_producers.Single().Produced);
        Assert.Equal(producer.Id, Header(sent, "traceparent"));
        Assert.Equal(traceState, Header(sent, "tracestate"));
    }

    [Fact]
    public async Task A_message_without_stored_context_is_published_in_a_new_trace()
    {
        using var listener = ListenToOutbox();
        using var publisher = Publisher();
        Activity? producer = null;
        _producers[0].OnProduce = _ => producer = Activity.Current;

        await publisher.PublishAsync(Message(), CancellationToken.None);

        Assert.NotNull(producer);
        Assert.Equal(ActivityKind.Producer, producer.Kind);
        Assert.NotEqual(default, producer.TraceId);
        Assert.Equal(default(ActivitySpanId), producer.ParentSpanId);
        var (_, sent) = Assert.Single(_producers.Single().Produced);
        Assert.Equal(producer.Id, Header(sent, "traceparent"));
    }

    [Fact]
    public async Task A_malformed_stored_context_falls_back_to_a_new_trace_and_still_publishes()
    {
        using var listener = ListenToOutbox();
        using var publisher = Publisher();
        Activity? producer = null;
        _producers[0].OnProduce = _ => producer = Activity.Current;

        await publisher.PublishAsync(Message(traceParent: "not-a-traceparent"), CancellationToken.None);

        Assert.NotNull(producer);
        Assert.Equal(ActivityKind.Producer, producer.Kind);
        Assert.NotEqual(default, producer.TraceId);
        Assert.Equal(default(ActivitySpanId), producer.ParentSpanId);
        var (_, sent) = Assert.Single(_producers.Single().Produced);
        Assert.Equal(producer.Id, Header(sent, "traceparent"));
    }

    [Fact]
    public async Task A_fatal_error_is_rethrown_and_the_next_publication_uses_a_new_producer()
    {
        using var publisher = Publisher();
        var fatal = new Error(ErrorCode.OutOfOrderSequenceNumber, "Broker: Out of order sequence number", isFatal: true);
        _producers[0].OnProduce = _ => throw FakeProducer.Failure(fatal);

        var exception = await Assert.ThrowsAsync<ProduceException<string?, byte[]>>(() =>
            publisher.PublishAsync(Message(), CancellationToken.None));
        Assert.Same(fatal, exception.Error);

        Assert.Equal(2, _producers.Count);
        Assert.True(_producers[0].Disposed);

        await publisher.PublishAsync(Message(), CancellationToken.None);
        Assert.Single(_producers[1].Produced);
    }

    [Fact]
    public async Task A_message_failed_by_a_fatal_producer_replaces_it_too()
    {
        // Messages that fail because the producer is in a fatal state report Local_Fatal without the fatal flag.
        using var publisher = Publisher();
        _producers[0].OnProduce = _ => throw FakeProducer.Failure(new Error(ErrorCode.Local_Fatal));

        await Assert.ThrowsAsync<ProduceException<string?, byte[]>>(() =>
            publisher.PublishAsync(Message(), CancellationToken.None));

        Assert.Equal(2, _producers.Count);
        Assert.True(_producers[0].Disposed);
    }

    [Theory]
    [InlineData(ErrorCode.Local_MsgTimedOut)]
    [InlineData(ErrorCode.Local_AllBrokersDown)]
    [InlineData(ErrorCode.UnknownTopicOrPart)]
    public async Task A_transient_error_is_rethrown_and_the_producer_is_kept(ErrorCode code)
    {
        using var publisher = Publisher();
        _producers[0].OnProduce = _ => throw FakeProducer.Failure(new Error(code));

        await Assert.ThrowsAsync<ProduceException<string?, byte[]>>(() =>
            publisher.PublishAsync(Message(), CancellationToken.None));

        Assert.Single(_producers);
        Assert.False(_producers[0].Disposed);
    }

    [Fact]
    public async Task Dispose_releases_the_current_producer_after_a_replacement()
    {
        var publisher = Publisher();
        _producers[0].OnProduce = _ => throw FakeProducer.Failure(new Error(ErrorCode.Local_Fatal));
        await Assert.ThrowsAsync<ProduceException<string?, byte[]>>(() =>
            publisher.PublishAsync(Message(), CancellationToken.None));

        publisher.Dispose();

        Assert.All(_producers, p => Assert.True(p.Disposed));
    }

    [Fact]
    public void The_producer_waits_for_every_replica_never_duplicates_and_does_not_linger()
    {
        using var publisher = Publisher();
        var config = publisher.CreateConfig();

        Assert.Equal("localhost:9092", config.BootstrapServers);
        Assert.Equal(KafkaOutboxPublisher.ClientId, config.ClientId);
        Assert.Equal(Acks.All, config.Acks);
        Assert.True(config.EnableIdempotence);
        Assert.Equal(0, config.LingerMs);
    }

    [Theory]
    // librdkafka may answer up to ~1 s late, so it gets at least 1.5 s less (10 % for long timeouts, at most half).
    [InlineData(5_000, 3_500, 3_500)]
    [InlineData(2_000, 1_000, 1_000)]
    [InlineData(60_000, 54_000, 30_000)]
    [InlineData(10, 5, 5)]
    [InlineData(2, 1, 1)]
    [InlineData(1, 1, 1)]
    public void Kafka_gives_up_before_the_relay_does(int publishTimeoutMs, int messageTimeoutMs, int requestTimeoutMs)
    {
        using var publisher = Publisher(publishTimeout: TimeSpan.FromMilliseconds(publishTimeoutMs));
        var config = publisher.CreateConfig();

        Assert.Equal(messageTimeoutMs, config.MessageTimeoutMs);
        Assert.Equal(requestTimeoutMs, config.RequestTimeoutMs);
    }

    [Fact]
    public void The_real_producer_accepts_the_configuration()
    {
        // librdkafka validates the configuration when the producer is built; no broker is contacted.
        using var publisher = new KafkaOutboxPublisher(
            "localhost:1", new KafkaOptions(), TimeSpan.FromSeconds(5), NullLogger<KafkaOutboxPublisher>.Instance);
    }

    private KafkaOutboxPublisher Publisher(KafkaOptions? options = null, TimeSpan? publishTimeout = null) =>
        new(
            "localhost:9092",
            options ?? new KafkaOptions(),
            publishTimeout ?? TimeSpan.FromSeconds(5),
            NullLogger<KafkaOutboxPublisher>.Instance,
            _ =>
            {
                var producer = new FakeProducer();
                _producers.Add(producer);
                return producer;
            });

    private static OutboxMessage Message(
        string? partitionKey = null,
        string? traceParent = null,
        string? traceState = null) => new()
        {
            Id = Guid.NewGuid(),
            Type = PostgresTicketSoldOutbox.TicketSoldType,
            OccurredAtUtc = new DateTime(2026, 11, 16, 8, 7, 30, DateTimeKind.Utc),
            Payload = """{"ticketCode":"TK-1"}""",
            PartitionKey = partitionKey,
            TraceParent = traceParent,
            TraceState = traceState
        };

    private static string Header(Message<string?, byte[]> message, string name) =>
        Encoding.UTF8.GetString(message.Headers.GetLastBytes(name));

    /// <summary>Lets the publisher create its producer span, which is what injects the headers.</summary>
    private static ActivityListener ListenToOutbox()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == OutboxTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
