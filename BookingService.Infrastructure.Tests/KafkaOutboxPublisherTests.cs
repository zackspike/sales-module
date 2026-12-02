using System.Text.Json;
using BookingService.Infrastructure.Messaging;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public sealed class KafkaOutboxPublisherTests : IClassFixture<KafkaFixture>
{
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(10);

    private readonly KafkaFixture _kafka;

    public KafkaOutboxPublisherTests(KafkaFixture kafka)
    {
        _kafka = kafka;
    }

    [Fact]
    public async Task A_ticketSold_message_reaches_its_topic_in_the_contract_envelope()
    {
        var (options, topic) = await TopicAsync();
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = PostgresTicketSoldOutbox.TicketSoldType,
            OccurredAtUtc = new DateTime(2026, 11, 16, 8, 7, 30, DateTimeKind.Utc),
            Payload = """{"purchaseId":"3f0b6a1e-8c1d-4c55-9b39-0d6c1b0f8a21","ticketCode":"TK-9f1c"}""",
            PartitionKey = "event-1"
        };

        using (var publisher = Publisher(options))
        {
            await publisher.PublishAsync(message, CancellationToken.None);
        }

        var before = DateTime.UtcNow.AddMinutes(-1);
        var delivered = Assert.Single(await _kafka.ConsumeAsync(topic, expected: 1));
        Assert.Equal("event-1", delivered.Message.Key);
        Assert.Equal(TimestampType.CreateTime, delivered.Message.Timestamp.Type);
        Assert.True(delivered.Message.Timestamp.UtcDateTime > before, "The timestamp must be the publication time.");
        Assert.Equal(message.Id.ToString(), KafkaFixture.Header(delivered, "messageId"));
        Assert.Equal("ticketSold", KafkaFixture.Header(delivered, "type"));
        Assert.Equal("application/json", KafkaFixture.Header(delivered, "content-type"));

        var envelope = JsonDocument.Parse(delivered.Message.Value).RootElement;
        Assert.Equal(message.Id, envelope.GetProperty("messageId").GetGuid());
        Assert.Equal("ticketSold", envelope.GetProperty("type").GetString());
        Assert.Equal(message.OccurredAtUtc, envelope.GetProperty("occurredAt").GetDateTime().ToUniversalTime());
        Assert.Equal("TK-9f1c", envelope.GetProperty("data").GetProperty("ticketCode").GetString());
    }

    [Fact]
    public async Task A_message_published_late_gets_the_publication_time_so_retention_does_not_drop_it()
    {
        var (options, topic) = await TopicAsync();
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Type = PostgresTicketSoldOutbox.TicketSoldType,
            // Waited in the outbox longer than the default topic retention (7 days).
            OccurredAtUtc = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc),
            Payload = "{}",
            PartitionKey = "event-1"
        };

        var before = DateTime.UtcNow.AddSeconds(-5);
        using (var publisher = Publisher(options))
        {
            await publisher.PublishAsync(message, CancellationToken.None);
        }

        var delivered = Assert.Single(await _kafka.ConsumeAsync(topic, expected: 1));
        Assert.True(delivered.Message.Timestamp.UtcDateTime >= before, "The timestamp must be the publication time.");

        // When the sale happened still travels in the envelope.
        var envelope = JsonDocument.Parse(delivered.Message.Value).RootElement;
        Assert.Equal(
            message.OccurredAtUtc,
            envelope.GetProperty("occurredAt").GetDateTime().ToUniversalTime());
    }

    [Fact]
    public async Task A_message_without_partition_key_is_published_without_key()
    {
        var (options, topic) = await TopicAsync();
        using (var publisher = Publisher(options))
        {
            await publisher.PublishAsync(Message(partitionKey: null), CancellationToken.None);
        }

        Assert.Null(Assert.Single(await _kafka.ConsumeAsync(topic, expected: 1)).Message.Key);
    }

    [Fact]
    public async Task Messages_with_the_same_key_land_in_one_partition_in_order()
    {
        var (options, topic) = await TopicAsync();
        var messages = Enumerable.Range(0, 10).Select(_ => Message(partitionKey: "event-1")).ToList();
        using (var publisher = Publisher(options))
        {
            foreach (var message in messages)
            {
                await publisher.PublishAsync(message, CancellationToken.None);
            }
        }

        var delivered = await _kafka.ConsumeAsync(topic, expected: messages.Count);
        Assert.Single(delivered.Select(d => d.Partition.Value).Distinct());
        Assert.Equal(
            messages.Select(m => m.Id.ToString()),
            delivered.OrderBy(d => d.Offset.Value).Select(d => KafkaFixture.Header(d, "messageId")));
    }

    [Fact]
    public async Task An_unreachable_broker_fails_the_publication()
    {
        // The default Outbox:PublishTimeout.
        var publishTimeout = new OutboxOptions().PublishTimeout;
        using var publisher = new KafkaOutboxPublisher(
            "127.0.0.1:1", new KafkaOptions(), publishTimeout, NullLogger<KafkaOutboxPublisher>.Instance);
        var started = DateTime.UtcNow;

        var exception = await Assert.ThrowsAsync<ProduceException<string?, byte[]>>(() =>
            publisher.PublishAsync(Message(partitionKey: null), CancellationToken.None));

        // librdkafka gives its verdict before the relay's own timeout would abandon the message.
        Assert.Equal(ErrorCode.Local_MsgTimedOut, exception.Error.Code);
        Assert.True(DateTime.UtcNow - started < publishTimeout, "librdkafka must give up before the publish timeout.");
    }

    [Fact]
    public async Task Publishing_to_a_topic_that_does_not_exist_yet_creates_it()
    {
        // Production relies on the broker creating topics on first use.
        var options = new KafkaOptions { TopicPrefix = $"booking.{Guid.NewGuid():N}." };
        var message = Message(partitionKey: "event-1");
        using (var publisher = Publisher(options))
        {
            await publisher.PublishAsync(message, CancellationToken.None);
        }

        var delivered = Assert.Single(await _kafka.ConsumeAsync(options.TopicPrefix + message.Type, expected: 1));
        Assert.Equal(message.Id.ToString(), KafkaFixture.Header(delivered, "messageId"));
    }

    [Fact]
    public async Task The_same_message_published_twice_keeps_its_messageId_for_consumers_to_deduplicate()
    {
        // At-least-once: a message republished after a failed update must be recognizable as the same one.
        var (options, topic) = await TopicAsync();
        var message = Message(partitionKey: "event-1");
        using (var publisher = Publisher(options))
        {
            await publisher.PublishAsync(message, CancellationToken.None);
            await publisher.PublishAsync(message, CancellationToken.None);
        }

        var delivered = await _kafka.ConsumeAsync(topic, expected: 2);
        Assert.Equal(2, delivered.Count);
        Assert.All(delivered, d => Assert.Equal(message.Id.ToString(), KafkaFixture.Header(d, "messageId")));
        Assert.Equal(delivered[0].Message.Value, delivered[1].Message.Value);
    }

    [Fact]
    public async Task Concurrent_publications_on_one_publisher_all_arrive()
    {
        var (options, topic) = await TopicAsync();
        var messages = Enumerable.Range(0, 20).Select(i => Message(partitionKey: $"event-{i % 4}")).ToList();
        using (var publisher = Publisher(options))
        {
            await Task.WhenAll(messages.Select(m => publisher.PublishAsync(m, CancellationToken.None)));
        }

        var delivered = await _kafka.ConsumeAsync(topic, expected: messages.Count);
        Assert.Equal(
            messages.Select(m => m.Id.ToString()).Order(),
            delivered.Select(d => KafkaFixture.Header(d, "messageId")).Order());
    }

    private static OutboxMessage Message(string? partitionKey) => new()
    {
        Id = Guid.NewGuid(),
        Type = PostgresTicketSoldOutbox.TicketSoldType,
        OccurredAtUtc = DateTime.UtcNow,
        Payload = "{}",
        PartitionKey = partitionKey
    };

    private KafkaOutboxPublisher Publisher(KafkaOptions options) =>
        new(_kafka.BootstrapServers, options, PublishTimeout, NullLogger<KafkaOutboxPublisher>.Instance);

    /// <summary>A topic of its own for each test: <c>{prefix}ticketSold</c>.</summary>
    private async Task<(KafkaOptions Options, string Topic)> TopicAsync()
    {
        var options = new KafkaOptions { TopicPrefix = $"booking.{Guid.NewGuid():N}." };
        var topic = options.TopicPrefix + PostgresTicketSoldOutbox.TicketSoldType;
        await _kafka.CreateTopicAsync(topic);
        return (options, topic);
    }
}
