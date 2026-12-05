using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// Publishes outbox messages to Kafka, to the topic <see cref="KafkaOptions.TopicPrefix"/> + type, keyed by
/// <see cref="OutboxMessage.PartitionKey"/> so related messages keep their order. <see cref="PublishAsync"/> returns
/// only once every in-sync replica stored the message (<c>acks=all</c>); the topic keeps it for consumers that
/// subscribe later.
/// <para>
/// The Kafka timestamp is the publication time, not <see cref="OutboxMessage.OccurredAtUtc"/> (that one travels in
/// the envelope): topic retention counts from the timestamp, so a backlog published days late must not be deleted
/// right away.
/// </para>
/// <para>
/// One producer is shared; it reconnects by itself, and it is replaced when librdkafka reports a fatal error,
/// which no producer recovers from. librdkafka gives up on a message before the publish timeout, so the
/// relay gets librdkafka's verdict instead of abandoning a message that may still be delivered (it would then be
/// published twice; consumers deduplicate by <c>messageId</c>).
/// </para>
/// </summary>
public sealed class KafkaOutboxPublisher : IOutboxPublisher, IDisposable
{
    public const string ClientId = "booking-service-outbox-relay";

    private const int TimeoutCheckMarginMs = 1_500;

    private readonly string _bootstrapServers;
    private readonly KafkaOptions _options;
    private readonly int _messageTimeoutMs;
    private readonly ILogger<KafkaOutboxPublisher> _logger;
    private readonly Func<ProducerConfig, IProducer<string?, byte[]>> _buildProducer;
    private readonly Lock _gate = new();
    private IProducer<string?, byte[]> _producer;

    public KafkaOutboxPublisher(
        string bootstrapServers,
        KafkaOptions options,
        TimeSpan publishTimeout,
        ILogger<KafkaOutboxPublisher> logger)
        : this(bootstrapServers, options, publishTimeout, logger, buildProducer: null)
    {
    }

    /// <param name="buildProducer">Builds the producer from its configuration; tests pass a fake.</param>
    internal KafkaOutboxPublisher(
        string bootstrapServers,
        KafkaOptions options,
        TimeSpan publishTimeout,
        ILogger<KafkaOutboxPublisher> logger,
        Func<ProducerConfig, IProducer<string?, byte[]>>? buildProducer)
    {
        _bootstrapServers = bootstrapServers;
        _options = options;
        _logger = logger;
        _buildProducer = buildProducer ?? BuildProducer;

        // librdkafka checks message timeouts about once a second, so it may answer up to ~1 s after its own timeout.
        // Leave that much room (10 % for long timeouts), but never more than half of the publish timeout.
        var timeoutMs = (int)Math.Ceiling(publishTimeout.TotalMilliseconds);
        var marginMs = Math.Min(timeoutMs / 2, Math.Max(timeoutMs / 10, TimeoutCheckMarginMs));
        _messageTimeoutMs = Math.Max(1, timeoutMs - marginMs);
        _producer = CreateProducer();
    }

    /// <exception cref="ProduceException{TKey, TValue}">The broker did not confirm the message.</exception>
    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var producer = Volatile.Read(ref _producer);
        var topic = _options.TopicPrefix + message.Type;
        using var activity = StartProducerActivity(message, topic);
        try
        {
            await producer.ProduceAsync(
                topic,
                new Message<string?, byte[]>
                {
                    Key = message.PartitionKey,
                    Value = OutboxEnvelope.Serialize(message),
                    Headers = HeadersOf(message, activity)
                },
                cancellationToken);
        }
        catch (KafkaException exception) when (exception.Error.IsFatal || exception.Error.Code == ErrorCode.Local_Fatal)
        {
            Replace(producer);
            throw;
        }
    }

    public void Dispose() => Volatile.Read(ref _producer).Dispose();

    /// <summary>
    /// Continues the trace stored with the message, or starts a new root for a message written before the
    /// <c>TraceParent</c> column existed (or outside a trace). Returns null when no listener is registered, in which
    /// case the message is published without a trace.
    /// </summary>
    private static Activity? StartProducerActivity(OutboxMessage message, string topic)
    {
        var activity = !string.IsNullOrWhiteSpace(message.TraceParent)
            && ActivityContext.TryParse(message.TraceParent, message.TraceState, isRemote: true, out var parent)
                ? OutboxTelemetry.ActivitySource.StartActivity($"{topic} send", ActivityKind.Producer, parent)
                : OutboxTelemetry.ActivitySource.StartActivity($"{topic} send", ActivityKind.Producer);

        if (activity is not null)
        {
            activity.SetTag("messaging.system", "kafka");
            activity.SetTag("messaging.destination.name", topic);
            activity.SetTag("messaging.operation.type", "send");
            activity.SetTag("messaging.message.id", message.Id.ToString());
        }

        return activity;
    }

    /// <summary>
    /// The message headers, including the producer span's W3C context so consumers continue the same trace. Only
    /// <c>traceparent</c>/<c>tracestate</c> travel: never baggage, so nothing personal leaks from an ambient activity.
    /// </summary>
    private static Headers HeadersOf(OutboxMessage message, Activity? activity)
    {
        var headers = new Headers
        {
            { "messageId", Encoding.UTF8.GetBytes(message.Id.ToString()) },
            { "type", Encoding.UTF8.GetBytes(message.Type) },
            { "content-type", "application/json"u8.ToArray() }
        };

        if (activity is { IdFormat: ActivityIdFormat.W3C, Id: { } traceParent })
        {
            headers.Add("traceparent", Encoding.UTF8.GetBytes(traceParent));
            if (!string.IsNullOrEmpty(activity.TraceStateString))
            {
                headers.Add("tracestate", Encoding.UTF8.GetBytes(activity.TraceStateString));
            }
        }

        return headers;
    }

    internal ProducerConfig CreateConfig() => new()
    {
        BootstrapServers = _bootstrapServers,
        ClientId = ClientId,
        Acks = Acks.All,
        // A retried send is not written twice, and the order of one key is kept.
        EnableIdempotence = true,
        // The relay awaits each message before the next one: waiting to batch would only add latency.
        LingerMs = 0,
        MessageTimeoutMs = _messageTimeoutMs,
        RequestTimeoutMs = Math.Min(_messageTimeoutMs, 30_000)
    };

    private IProducer<string?, byte[]> CreateProducer() => _buildProducer(CreateConfig());

    private IProducer<string?, byte[]> BuildProducer(ProducerConfig config) =>
        new ProducerBuilder<string?, byte[]>(config)
            .SetLogHandler((_, log) => _logger.Log(
                (LogLevel)log.LevelAs(LogLevelType.MicrosoftExtensionsLogging),
                "librdkafka {Facility}: {Message}",
                log.Facility,
                log.Message))
            .SetErrorHandler((_, error) => _logger.Log(
                error.IsFatal ? LogLevel.Error : LogLevel.Warning,
                "Kafka producer error {Code} (fatal: {IsFatal}): {Reason}",
                error.Code,
                error.IsFatal,
                error.Reason))
            .Build();

    /// <summary>
    /// Swaps a producer in a fatal state for a new one; the message that failed stays pending in the outbox.
    /// </summary>
    private void Replace(IProducer<string?, byte[]> failed)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_producer, failed))
            {
                return;
            }

            Volatile.Write(ref _producer, CreateProducer());
        }

        _logger.LogError("The Kafka producer hit a fatal error and was replaced.");
        failed.Dispose();
    }
}
