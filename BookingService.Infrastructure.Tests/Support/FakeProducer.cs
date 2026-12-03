using Confluent.Kafka;

namespace BookingService.Infrastructure.Tests.Support;

/// <summary>
/// A Kafka producer that never reaches a broker: <see cref="ProduceAsync(string, Message{string?, byte[]}, CancellationToken)"/>
/// records the message and runs <see cref="OnProduce"/>, which may throw to simulate a broker error.
/// </summary>
public sealed class FakeProducer : IProducer<string?, byte[]>
{
    public List<(string Topic, Message<string?, byte[]> Message)> Produced { get; } = [];

    /// <summary>Runs for each message; throw from it to fail the publication.</summary>
    public Action<Message<string?, byte[]>>? OnProduce { get; set; }

    public bool Disposed { get; private set; }

    public Task<DeliveryResult<string?, byte[]>> ProduceAsync(
        string topic,
        Message<string?, byte[]> message,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Produced.Add((topic, message));
        OnProduce?.Invoke(message);
        return Task.FromResult(new DeliveryResult<string?, byte[]>
        {
            Topic = topic,
            Message = message,
            Status = PersistenceStatus.Persisted
        });
    }

    public void Dispose() => Disposed = true;

    /// <summary>A <see cref="ProduceException{TKey, TValue}"/> such as librdkafka raises for <paramref name="error"/>.</summary>
    public static ProduceException<string?, byte[]> Failure(Error error) =>
        new(error, new DeliveryResult<string?, byte[]> { Status = PersistenceStatus.NotPersisted });

    public Handle Handle => throw new NotSupportedException();

    public string Name => "fake-producer";

    public int AddBrokers(string brokers) => throw new NotSupportedException();

    public void SetSaslCredentials(string username, string password) => throw new NotSupportedException();

    public Task<DeliveryResult<string?, byte[]>> ProduceAsync(
        TopicPartition topicPartition,
        Message<string?, byte[]> message,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public void Produce(
        string topic,
        Message<string?, byte[]> message,
        Action<DeliveryReport<string?, byte[]>>? deliveryHandler = null) => throw new NotSupportedException();

    public void Produce(
        TopicPartition topicPartition,
        Message<string?, byte[]> message,
        Action<DeliveryReport<string?, byte[]>>? deliveryHandler = null) => throw new NotSupportedException();

    public int Poll(TimeSpan timeout) => throw new NotSupportedException();

    public int Flush(TimeSpan timeout) => throw new NotSupportedException();

    public void Flush(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public void InitTransactions(TimeSpan timeout) => throw new NotSupportedException();

    public void BeginTransaction() => throw new NotSupportedException();

    public void CommitTransaction(TimeSpan timeout) => throw new NotSupportedException();

    public void CommitTransaction() => throw new NotSupportedException();

    public void AbortTransaction(TimeSpan timeout) => throw new NotSupportedException();

    public void AbortTransaction() => throw new NotSupportedException();

    public void SendOffsetsToTransaction(
        IEnumerable<TopicPartitionOffset> offsets,
        IConsumerGroupMetadata groupMetadata,
        TimeSpan timeout) => throw new NotSupportedException();
}
