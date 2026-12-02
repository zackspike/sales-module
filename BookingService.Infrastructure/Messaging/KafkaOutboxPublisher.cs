using System.Text;
using Confluent.Kafka;

namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// Publishes outbox messages to Kafka, to the topic <see cref="KafkaOptions.TopicPrefix"/> + type, keyed by
/// <see cref="OutboxMessage.PartitionKey"/> so related messages keep their order. <see cref="PublishAsync"/> returns
/// only once every in-sync replica stored the message (<c>acks=all</c>); the topic keeps it for consumers that
/// subscribe later.
/// <para>
/// One producer is shared; it reconnects by itself. A message the broker does not confirm within the publish
/// timeout fails instead of being delivered late, after the relay has already moved on.
/// </para>
/// </summary>
public sealed class KafkaOutboxPublisher : IOutboxPublisher, IDisposable
{
    public const string ClientId = "booking-service-outbox-relay";

    private readonly IProducer<string?, byte[]> _producer;
    private readonly KafkaOptions _options;

    public KafkaOutboxPublisher(string bootstrapServers, KafkaOptions options, TimeSpan publishTimeout)
    {
        var timeoutMs = (int)Math.Ceiling(publishTimeout.TotalMilliseconds);
        _producer = new ProducerBuilder<string?, byte[]>(new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            ClientId = ClientId,
            Acks = Acks.All,
            // A retried send is not written twice, and the order of one key is kept.
            EnableIdempotence = true,
            MessageTimeoutMs = timeoutMs,
            RequestTimeoutMs = Math.Min(timeoutMs, 30_000)
        }).Build();
        _options = options;
    }

    /// <exception cref="ProduceException{TKey, TValue}">The broker did not confirm the message.</exception>
    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await _producer.ProduceAsync(
            _options.TopicPrefix + message.Type,
            new Message<string?, byte[]>
            {
                Key = message.PartitionKey,
                Value = OutboxEnvelope.Serialize(message),
                Timestamp = new Timestamp(DateTime.SpecifyKind(message.OccurredAtUtc, DateTimeKind.Utc)),
                Headers = new Headers
                {
                    { "messageId", Encoding.UTF8.GetBytes(message.Id.ToString()) },
                    { "type", Encoding.UTF8.GetBytes(message.Type) },
                    { "content-type", "application/json"u8.ToArray() }
                }
            },
            cancellationToken);
    }

    public void Dispose() => _producer.Dispose();
}
