using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// The broker goes down and comes back while the relay keeps running. A class of its own: it pauses its broker,
/// which would break any other test sharing it. Requires Docker (PostgreSQL and Kafka containers).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class KafkaOutageTests : IClassFixture<KafkaFixture>, IAsyncLifetime
{
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(3);

    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly KafkaFixture _kafka;
    private readonly KafkaOptions _topics = new() { TopicPrefix = $"booking.{Guid.NewGuid():N}." };

    public KafkaOutageTests(PostgresFixture postgres, KafkaFixture kafka)
    {
        _options = postgres.Options;
        _kafka = kafka;

        // The relay reads every pending row, so each test starts from an empty outbox.
        using var db = new BookingDbContext(_options);
        db.OutboxMessages.ExecuteDelete();
    }

    private string Topic => _topics.TopicPrefix + PostgresTicketSoldOutbox.TicketSoldType;

    public Task InitializeAsync() => _kafka.CreateTopicAsync(Topic);

    // Never leave the broker paused, even when the test fails halfway.
    public Task DisposeAsync() => _kafka.UnpauseAsync().ContinueWith(_ => { });

    [Fact]
    public async Task Messages_wait_while_the_broker_is_down_and_all_arrive_in_order_once_it_is_back()
    {
        var ids = await AddMessagesAsync(6);
        using var publisher = new KafkaOutboxPublisher(
            _kafka.BootstrapServers, _topics, PublishTimeout, NullLogger<KafkaOutboxPublisher>.Instance);
        var relay = Relay(publisher);

        await _kafka.PauseAsync();
        Assert.Equal(0, await relay.RelayPendingAsync(CancellationToken.None));

        var waiting = await MessagesAsync();
        Assert.All(waiting, m => Assert.Null(m.PublishedAtUtc));
        var failed = waiting.Single(m => m.Id == ids[0]);
        Assert.Equal(1, failed.Attempts);
        Assert.False(string.IsNullOrEmpty(failed.LastError));

        await _kafka.UnpauseAsync();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while ((await MessagesAsync()).Any(m => m.PublishedAtUtc is null) && DateTime.UtcNow < deadline)
        {
            await relay.RelayPendingAsync(CancellationToken.None);
        }

        var published = await MessagesAsync();
        Assert.All(published, m => Assert.NotNull(m.PublishedAtUtc));
        Assert.Null(published.Single(m => m.Id == ids[0]).LastError);

        // A message the broker stored right before the outage may arrive twice (at least once); each key keeps
        // the order of first arrival.
        var delivered = await _kafka.ConsumeAsync(Topic, expected: ids.Count);
        var receivedIds = delivered.Select(d => KafkaFixture.Header(d, "messageId")).ToList();
        Assert.Equal(ids.Select(id => id.ToString()).Order(), receivedIds.Distinct().Order());
        foreach (var key in delivered.GroupBy(d => d.Message.Key))
        {
            var firstArrivals = key
                .OrderBy(d => d.Offset.Value)
                .Select(d => KafkaFixture.Header(d, "messageId"))
                .Distinct()
                .ToList();
            Assert.Equal(firstArrivals.OrderBy(id => ids.IndexOf(Guid.Parse(id))), firstArrivals);
        }
    }

    private OutboxRelay Relay(IOutboxPublisher publisher)
    {
        var services = new ServiceCollection()
            .AddScoped(_ => new BookingDbContext(_options))
            .BuildServiceProvider();

        return new OutboxRelay(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            new OutboxOptions { PublishTimeout = PublishTimeout },
            NullLogger<OutboxRelay>.Instance);
    }

    /// <summary>Adds <paramref name="count"/> pending messages over two keys and returns their ids, oldest first.</summary>
    private async Task<List<Guid>> AddMessagesAsync(int count)
    {
        var start = DateTime.UtcNow.AddMinutes(-1);
        var ids = new List<Guid>();
        await using var db = new BookingDbContext(_options);
        for (var i = 0; i < count; i++)
        {
            var message = new OutboxMessage
            {
                Id = Guid.NewGuid(),
                Type = PostgresTicketSoldOutbox.TicketSoldType,
                OccurredAtUtc = start.AddMilliseconds(i),
                Payload = $$"""{"ticketCode":"TK-{{i}}"}""",
                PartitionKey = $"event-{i % 2}"
            };
            db.OutboxMessages.Add(message);
            ids.Add(message.Id);
        }

        await db.SaveChangesAsync();
        return ids;
    }

    private async Task<List<OutboxMessage>> MessagesAsync()
    {
        await using var db = new BookingDbContext(_options);
        return await db.OutboxMessages.AsNoTracking().ToListAsync();
    }
}
