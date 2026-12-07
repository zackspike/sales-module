using System.Diagnostics;
using System.Globalization;
using System.Text;
using BookingService.Infrastructure.EventService;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.Persistence.Configurations;
using BookingService.Infrastructure.VenueService;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// Keeps Booking's <c>events</c> table in step with EventService by consuming its <c>events.lifecycle</c> topic
/// (group <c>booking-service</c>). Every message carries the full event, so each one is an upsert, and one whose
/// <c>version</c> is not above the stored one changes nothing: delivery is at least once.
/// <para>
/// The topic keeps 7 days and is not compacted, so it does not hold every event's latest state. On the first start
/// (no committed offset, also once the group's offsets expire) or when the retention removed messages this group
/// never read, the published events are loaded from EventService first; then the topic is read from its oldest
/// message, and what the load already had is dropped by its version.
/// </para>
/// <para>
/// An offset is stored only once its message was applied or dropped, so a message is never lost; a message that
/// cannot be read is logged and skipped. A message the database fails to store is read again after
/// <see cref="EventLifecycleOptions.RetryDelay"/>. Any other failure (broker, or the load) starts over with
/// exponential backoff and jitter from <see cref="EventLifecycleOptions.RetryDelay"/> up to <see cref="MaxRetryDelay"/>,
/// and never sooner than EventService's <c>Retry-After</c>.
/// </para>
/// <para>
/// EventService's contract allows retrying only a timeout, <c>429</c> or <c>503</c>; the gateway's <c>502</c> and
/// <c>504</c> are not EventService's answer and are retried too. Any other error answer to the
/// load (a wrong <c>EventService:BaseUrl</c> gets a <c>404</c>) is logged as critical and the consumer stops until
/// the service restarts. The consumer never stops the host.
/// </para>
/// </summary>
public sealed class EventLifecycleConsumer : BackgroundService
{
    public const string ClientId = "booking-service-events-consumer";

    /// <summary>The longest backoff between failed attempts, unless <see cref="EventLifecycleOptions.RetryDelay"/> is longer.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan KafkaTimeout = TimeSpan.FromSeconds(10);

    // Task.Delay takes at most int.MaxValue milliseconds.
    private static readonly TimeSpan LongestDelay = TimeSpan.FromMilliseconds(int.MaxValue);

    private readonly string _bootstrapServers;
    private readonly EventLifecycleOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EventLifecycleConsumer> _logger;
    private readonly EventInventorySync? _inventorySync;

    // Failed attempts in a row, for the backoff; reset once a consumer subscribes.
    private int _failures;

    public EventLifecycleConsumer(
        string bootstrapServers,
        EventLifecycleOptions options,
        IServiceScopeFactory scopeFactory,
        ILogger<EventLifecycleConsumer> logger,
        EventInventorySync? inventorySync = null)
    {
        _bootstrapServers = bootstrapServers;
        _options = options;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _inventorySync = inventorySync;
    }

    // Consume blocks its thread, so the loop runs off the host's startup path.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Run(() => RunAsync(stoppingToken), CancellationToken.None);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var consumer = BuildConsumer();
                try
                {
                    if (!await ConsumeAsync(consumer, stoppingToken))
                    {
                        return;
                    }
                }
                finally
                {
                    Close(consumer);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                var delay = RetryDelayFor(
                    _failures++,
                    _options.RetryDelay,
                    (exception as EventServiceUnavailableException)?.RetryAfter,
                    Random.Shared);
                _logger.LogError(exception, "Consuming {Topic} failed; retrying in {RetryDelay}.", _options.Topic, delay);

                if (!await DelayAsync(delay, stoppingToken))
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// How long to wait after <paramref name="failures"/> failed attempts in a row: exponential from
    /// <paramref name="baseDelay"/> up to <see cref="MaxRetryDelay"/>, with equal jitter (half fixed, half random) so
    /// instances that failed together do not all retry together, and never less than <paramref name="retryAfter"/>.
    /// </summary>
    internal static TimeSpan RetryDelayFor(int failures, TimeSpan baseDelay, TimeSpan? retryAfter, Random random)
    {
        var cap = baseDelay > MaxRetryDelay ? baseDelay : MaxRetryDelay;
        var ceiling = Math.Min(
            baseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failures, 30)),
            cap.TotalMilliseconds);
        var delay = TimeSpan.FromMilliseconds((ceiling / 2) + (random.NextDouble() * ceiling / 2));

        if (retryAfter is { } wait && wait > delay)
        {
            delay = wait;
        }

        return delay > LongestDelay ? LongestDelay : delay;
    }

    /// <summary>Returns false when the consumer must stop: the host is stopping, or the load cannot be retried.</summary>
    private async Task<bool> ConsumeAsync(IConsumer<string?, byte[]> consumer, CancellationToken stoppingToken)
    {
        if (NeedsInitialLoad(consumer))
        {
            try
            {
                await LoadFromEventServiceAsync(stoppingToken);
            }
            catch (HttpRequestException exception) when (exception.StatusCode is { } status)
            {
                _logger.LogCritical(
                    exception,
                    "EventService answered {StatusCode} to the load that must precede {Topic}. EventService's contract "
                    + "does not allow retrying it, so {Topic} is not consumed until the service restarts. "
                    + "Check EventService:BaseUrl.",
                    (int)status,
                    _options.Topic,
                    _options.Topic);
                return false;
            }
        }

        consumer.Subscribe(_options.Topic);
        _failures = 0;
        while (true)
        {
            ConsumeResult<string?, byte[]> result;
            try
            {
                result = consumer.Consume(stoppingToken);
            }
            catch (ConsumeException exception) when (!exception.Error.IsFatal)
            {
                // E.g. the topic does not exist yet. A fatal error goes up and the consumer is built again.
                _logger.LogWarning(
                    "Reading {Topic} failed ({Code}: {Reason}); retrying in {RetryDelay}.",
                    _options.Topic,
                    exception.Error.Code,
                    exception.Error.Reason,
                    _options.RetryDelay);
                if (!await DelayAsync(_options.RetryDelay, stoppingToken))
                {
                    return false;
                }

                continue;
            }

            try
            {
                await HandleAsync(result, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // The database is likely down: read the same message again, never skip it.
                _logger.LogError(
                    exception,
                    "Applying {Topic} [{Partition}] @{Offset} failed; retrying in {RetryDelay}.",
                    result.Topic,
                    result.Partition.Value,
                    result.Offset.Value,
                    _options.RetryDelay);
                consumer.Seek(result.TopicPartitionOffset);
                if (!await DelayAsync(_options.RetryDelay, stoppingToken))
                {
                    return false;
                }

                continue;
            }

            consumer.StoreOffset(result);
        }
    }

    private async Task HandleAsync(ConsumeResult<string?, byte[]> result, CancellationToken cancellationToken)
    {
        // Current while the message is handled, so the database spans and the log lines join its trace.
        using var activity = StartConsumerActivity(result);

        // The payload is never logged.
        if (EventLifecycleMessage.TryParse(result.Message.Value, out var textOverLimit) is not { } @event)
        {
            if (textOverLimit is not null)
            {
                _logger.LogWarning(
                    "Skipped {Topic} [{Partition}] @{Offset}: its {Field} is longer than the {MaxLength} characters EventService allows.",
                    result.Topic,
                    result.Partition.Value,
                    result.Offset.Value,
                    textOverLimit,
                    EventConfiguration.MaxTextLength);
                return;
            }

            _logger.LogWarning(
                "Skipped {Topic} [{Partition}] @{Offset}: the message cannot be read.",
                result.Topic,
                result.Partition.Value,
                result.Offset.Value);
            return;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var replica = scope.ServiceProvider.GetRequiredService<PostgresEventReplica>();
        if (!await replica.UpsertAsync(@event, cancellationToken))
        {
            _logger.LogDebug(
                "Dropped version {Version} of event {EventId}: that version or a later one is already stored.",
                @event.Version,
                @event.Id);
            return;
        }

        // A new event, or a new venue or map version, needs its inventory built.
        _inventorySync?.Signal();
    }

    /// <summary>
    /// Starts the span of one message, as a child of the producer's span when the message carries a W3C
    /// <c>traceparent</c> header (EventService's relay sends it); without it, or when it is malformed, the span starts
    /// a new trace and the message is handled all the same. Returns null when no listener is registered.
    /// </summary>
    private Activity? StartConsumerActivity(ConsumeResult<string?, byte[]> result)
    {
        var name = $"{result.Topic} process";
        var headers = result.Message.Headers;
        var activity = headers is not null
            // Kafka tells a null header value apart from an empty one: a null traceparent is a missing one.
            && headers.TryGetLastBytes("traceparent", out var traceParent)
            && traceParent is not null
            && ActivityContext.TryParse(
                Encoding.UTF8.GetString(traceParent),
                headers.TryGetLastBytes("tracestate", out var traceState) && traceState is not null
                    ? Encoding.UTF8.GetString(traceState)
                    : null,
                isRemote: true,
                out var parent)
                ? OutboxTelemetry.ActivitySource.StartActivity(name, ActivityKind.Consumer, parent)
                : OutboxTelemetry.ActivitySource.StartActivity(name, ActivityKind.Consumer);

        if (activity is not null)
        {
            activity.SetTag("messaging.system", "kafka");
            activity.SetTag("messaging.destination.name", result.Topic);
            activity.SetTag("messaging.operation.type", "process");
            activity.SetTag("messaging.consumer.group.name", _options.GroupId);
            activity.SetTag("messaging.destination.partition.id", result.Partition.Value.ToString(CultureInfo.InvariantCulture));
            activity.SetTag("messaging.kafka.offset", result.Offset.Value);
        }

        return activity;
    }

    /// <summary>
    /// True on the group's first start (no partition has a committed offset, also when the topic does not exist
    /// yet or the group's offsets expired) or when a partition lost messages this group never read.
    /// </summary>
    private bool NeedsInitialLoad(IConsumer<string?, byte[]> consumer)
    {
        using var admin = new DependentAdminClientBuilder(consumer.Handle).Build();
        var topic = admin.GetMetadata(_options.Topic, KafkaTimeout).Topics.SingleOrDefault();
        if (topic is null || topic.Error.IsError || topic.Partitions.Count == 0)
        {
            return true;
        }

        var committed = consumer.Committed(
            topic.Partitions.Select(p => new TopicPartition(_options.Topic, p.PartitionId)),
            KafkaTimeout);
        if (committed.All(c => c.Offset == Offset.Unset))
        {
            return true;
        }

        return committed.Any(c =>
        {
            var next = c.Offset == Offset.Unset ? 0 : c.Offset.Value;
            return next < consumer.QueryWatermarkOffsets(c.TopicPartition, KafkaTimeout).Low.Value;
        });
    }

    private async Task LoadFromEventServiceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<EventServiceClient>();
        var replica = scope.ServiceProvider.GetRequiredService<PostgresEventReplica>();

        var read = 0;
        var stored = 0;
        await foreach (var @event in client.GetPublishedEventsAsync(cancellationToken))
        {
            read++;
            if (await replica.UpsertAsync(@event, cancellationToken))
            {
                stored++;
            }
        }

        if (stored > 0)
        {
            _inventorySync?.Signal();
        }

        _logger.LogInformation(
            "Loaded the published events from EventService before consuming {Topic}: {Read} read, {Stored} stored.",
            _options.Topic,
            read,
            stored);
    }

    private IConsumer<string?, byte[]> BuildConsumer() =>
        new ConsumerBuilder<string?, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _bootstrapServers,
            GroupId = _options.GroupId,
            ClientId = ClientId,
            // Offsets are committed in the background, but only those stored after a message was handled.
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = AutoOffsetReset.Earliest
        })
            .SetLogHandler((_, log) => _logger.Log(
                (LogLevel)log.LevelAs(LogLevelType.MicrosoftExtensionsLogging),
                "librdkafka {Facility}: {Message}",
                log.Facility,
                log.Message))
            .SetErrorHandler((_, error) => _logger.Log(
                error.IsFatal ? LogLevel.Error : LogLevel.Warning,
                "Kafka consumer error {Code} (fatal: {IsFatal}): {Reason}",
                error.Code,
                error.IsFatal,
                error.Reason))
            .Build();

    /// <summary>Commits the stored offsets and leaves the group, so its partitions move to another instance at once.</summary>
    private void Close(IConsumer<string?, byte[]> consumer)
    {
        try
        {
            consumer.Close();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The {Topic} consumer did not close cleanly.", _options.Topic);
        }
    }

    /// <summary>Waits <paramref name="delay"/>; false if the host is stopping.</summary>
    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
