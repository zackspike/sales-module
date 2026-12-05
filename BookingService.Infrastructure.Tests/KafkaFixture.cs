using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Testcontainers.Kafka;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// Starts a disposable Kafka broker (Docker is required) shared by the tests of a class. Each test works on its own
/// topics, created with <see cref="CreateTopicAsync"/>.
/// </summary>
public sealed class KafkaFixture : IAsyncLifetime
{
    /// <summary>As many partitions as the production broker gives auto-created topics.</summary>
    public const int Partitions = 3;

    // Same image as production and docker-compose.yml.
    private readonly KafkaContainer _container = new KafkaBuilder("apache/kafka:4.4.0").Build();

    public string BootstrapServers => _container.GetBootstrapAddress();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Freezes the broker: connections stay open but nothing answers, as in a network outage.</summary>
    public Task PauseAsync() => _container.PauseAsync();

    public Task UnpauseAsync() => _container.UnpauseAsync();

    /// <param name="partitions">One keeps the order of every message, not only of each key.</param>
    public async Task CreateTopicAsync(string topic, int partitions = Partitions)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = partitions, ReplicationFactor = 1 }]);
    }

    /// <summary>
    /// Reads every partition of <paramref name="topic"/> from the beginning until <paramref name="expected"/>
    /// messages arrived (or 30 s passed), then keeps reading for <paramref name="settle"/> to catch any extra one.
    /// </summary>
    public Task<List<ConsumeResult<string?, byte[]>>> ConsumeAsync(string topic, int expected, TimeSpan? settle = null) =>
        Task.Run(() =>
        {
            using var consumer = new ConsumerBuilder<string?, byte[]>(new ConsumerConfig
            {
                BootstrapServers = BootstrapServers,
                GroupId = $"test-{Guid.NewGuid():N}",
                EnableAutoCommit = false
            }).Build();
            // Every partition the topic has: an auto-created topic gets the broker's default count, not Partitions.
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();
            var partitions = admin.GetMetadata(topic, TimeSpan.FromSeconds(10)).Topics.Single().Partitions;
            consumer.Assign(partitions.Select(p => new TopicPartitionOffset(topic, p.PartitionId, Offset.Beginning)));

            var received = new List<ConsumeResult<string?, byte[]>>();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (received.Count < expected && DateTime.UtcNow < deadline)
            {
                if (consumer.Consume(TimeSpan.FromMilliseconds(200)) is { } result)
                {
                    received.Add(result);
                }
            }

            var settleUntil = DateTime.UtcNow + (settle ?? TimeSpan.FromSeconds(1));
            while (DateTime.UtcNow < settleUntil)
            {
                if (consumer.Consume(TimeSpan.FromMilliseconds(200)) is { } result)
                {
                    received.Add(result);
                }
            }

            consumer.Close();
            return received;
        });

    public static string Header(ConsumeResult<string?, byte[]> result, string name) =>
        Encoding.UTF8.GetString(result.Message.Headers.GetLastBytes(name));
}
