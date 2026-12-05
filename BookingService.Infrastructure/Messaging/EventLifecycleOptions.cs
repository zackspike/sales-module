namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// <c>EventLifecycle</c> configuration section, read by <see cref="EventLifecycleConsumer"/>. The connection is the
/// same <c>ConnectionStrings:Kafka</c> the <c>ticketSold</c> relay uses.
/// </summary>
public sealed class EventLifecycleOptions
{
    /// <summary>EventService's topic. Not prefixed with <see cref="KafkaOptions.TopicPrefix"/>: Booking does not own it.</summary>
    public string Topic { get; init; } = "events.lifecycle";

    /// <summary>The consumer group EventService's contract gives Booking.</summary>
    public string GroupId { get; init; } = "booking-service";

    /// <summary>How long the consumer waits before retrying after a failure (broker, database or EventService).</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);
}
