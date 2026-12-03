namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// <c>Kafka</c> configuration section. The connection itself is <c>ConnectionStrings:Kafka</c>: the bootstrap
/// servers as <c>host:port</c> (e.g. <c>localhost:9092</c>; in production, the broker's <c>bootstrapServers</c>).
/// </summary>
public sealed class KafkaOptions
{
    /// <summary>
    /// Each message goes to the topic <c>{TopicPrefix}{type}</c>, so <c>ticketSold</c> goes to
    /// <c>booking.ticketSold</c>. Only ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c> are allowed.
    /// </summary>
    public string TopicPrefix { get; init; } = "booking.";
}
