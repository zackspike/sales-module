using System.Diagnostics;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using BookingService.Application.Purchases.Commands;
using BookingService.Infrastructure.Caching;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// From "Pagar" to the consumer's topic with every real piece Booking owns: handler, PostgreSQL sale and outbox,
/// relay and Kafka publisher. Requires Docker (PostgreSQL and Kafka containers).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class TicketSoldPipelineTests : IClassFixture<KafkaFixture>, IAsyncLifetime
{
    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly KafkaFixture _kafka;
    private readonly PostgresTestData _data;
    private const string PurchaseActivitySourceName = "BookingService.Tests.Purchase";

    private readonly CopyingPurchaseSessionStore _sessions = new();
    private readonly KafkaOptions _topics = new() { TopicPrefix = $"booking.{Guid.NewGuid():N}." };

    public TicketSoldPipelineTests(PostgresFixture postgres, KafkaFixture kafka)
    {
        _options = postgres.Options;
        _kafka = kafka;
        _data = new PostgresTestData(_options);

        // The relay reads every pending row, so each test starts from an empty outbox.
        using var db = new BookingDbContext(_options);
        db.OutboxMessages.ExecuteDelete();
    }

    private string Topic => _topics.TopicPrefix + PostgresTicketSoldOutbox.TicketSoldType;

    public Task InitializeAsync() => _kafka.CreateTopicAsync(Topic);

    public Task DisposeAsync()
    {
        _data.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_paid_purchase_reaches_the_topic_once_per_ticket_with_the_ticket_data()
    {
        var (eventId, seats) = _data.SeedEvent(3);
        var purchase = await SessionAsync(eventId, seats);
        var result = await PayAsync(purchase.Id, PaymentCallStatus.Succeeded);
        Assert.Equal(ConfirmPurchaseStatus.Purchased, result.Status);

        using var publisher = Publisher();
        Assert.Equal(3, await Relay(publisher).RelayPendingAsync(CancellationToken.None));

        var delivered = await ConsumeAsync(expected: 3);
        Assert.Equal(3, delivered.Count);
        var outboxIds = (await PendingOrPublishedAsync()).Select(m => m.Id.ToString()).Order();
        Assert.Equal(outboxIds, delivered.Select(d => d.MessageId).Order());

        // Keyed by event: the sales of one event share a partition and keep their order.
        Assert.All(delivered, d => Assert.Equal(eventId.ToString(), d.Key));

        foreach (var ticket in result.Purchase!.Tickets)
        {
            var data = delivered.Single(d => d.Data.GetProperty("ticketCode").GetString() == ticket.TicketCode).Data;
            Assert.Equal(purchase.Id, data.GetProperty("purchaseId").GetGuid());
            Assert.Equal(ticket.EventId, data.GetProperty("eventId").GetGuid());
            Assert.Equal(ticket.EventSeatId, data.GetProperty("eventSeatId").GetGuid());
            Assert.Equal(ticket.HolderName, data.GetProperty("holderName").GetString());
            Assert.Equal(ticket.HolderEmail, data.GetProperty("holderEmail").GetString());
            Assert.Equal(ticket.SoldAtUtc, data.GetProperty("soldAt").GetDateTime().ToUniversalTime(), TimeSpan.FromMilliseconds(1));
        }
    }

    [Fact]
    public async Task The_purchase_trace_reaches_the_published_message_header()
    {
        using var listener = ListenTo(OutboxTelemetry.ActivitySourceName, PurchaseActivitySourceName);
        using var purchaseSource = new ActivitySource(PurchaseActivitySourceName);
        var (eventId, seats) = _data.SeedEvent(2);
        var purchase = await SessionAsync(eventId, seats);

        string traceParent;
        using (var purchaseActivity = purchaseSource.StartActivity("purchase"))
        {
            Assert.NotNull(purchaseActivity);
            traceParent = purchaseActivity.Id!;
            Assert.Equal(
                ConfirmPurchaseStatus.Purchased,
                (await PayAsync(purchase.Id, PaymentCallStatus.Succeeded)).Status);
        }

        // The sale stored the purchase's context with each message, even though the relay runs later.
        var outbox = await PendingOrPublishedAsync();
        Assert.Equal(2, outbox.Count);
        Assert.All(outbox, message => Assert.Equal(traceParent, message.TraceParent));

        using var publisher = Publisher();
        Assert.Equal(2, await Relay(publisher).RelayPendingAsync(CancellationToken.None));

        var traceId = traceParent.Split('-')[1];
        var delivered = await _kafka.ConsumeAsync(Topic, expected: 2);
        Assert.Equal(2, delivered.Count);
        Assert.All(delivered, result =>
            Assert.Equal(traceId, KafkaFixture.Header(result, "traceparent").Split('-')[1]));
    }

    [Fact]
    public async Task A_failed_capture_publishes_nothing()
    {
        var (eventId, seats) = _data.SeedEvent(2);
        var purchase = await SessionAsync(eventId, seats);
        Assert.Equal(ConfirmPurchaseStatus.PaymentUnavailable, (await PayAsync(purchase.Id, PaymentCallStatus.Unavailable)).Status);

        using var publisher = Publisher();
        Assert.Equal(0, await Relay(publisher).RelayPendingAsync(CancellationToken.None));
        Assert.Empty(await ConsumeAsync(expected: 0));
    }

    [Fact]
    public async Task Two_relays_running_together_deliver_every_message_once_and_in_order_per_key()
    {
        await AddMessagesAsync(50);
        var order = (await PendingOrPublishedAsync())
            .OrderBy(m => m.OccurredAtUtc)
            .Select(m => m.Id.ToString())
            .ToList();
        using var first = Publisher();
        using var second = Publisher();
        var options = new OutboxOptions { BatchSize = 7, PublishTimeout = TimeSpan.FromSeconds(10) };
        var relays = new[] { Relay(first, options), Relay(second, options) };

        int published;
        do
        {
            var counts = await Task.WhenAll(relays.Select(r => r.RelayPendingAsync(CancellationToken.None)));
            published = counts.Sum();
        }
        while (published > 0);

        var delivered = await _kafka.ConsumeAsync(Topic, expected: 50);
        Assert.Equal(50, delivered.Count);
        Assert.Equal(50, delivered.Select(d => KafkaFixture.Header(d, "messageId")).Distinct().Count());
        Assert.All(await PendingOrPublishedAsync(), m => Assert.NotNull(m.PublishedAtUtc));

        // Keyed by event: each key lands in one partition, oldest first.
        foreach (var key in delivered.GroupBy(d => d.Message.Key))
        {
            Assert.Single(key.Select(d => d.Partition.Value).Distinct());
            var ids = key.OrderBy(d => d.Offset.Value).Select(d => KafkaFixture.Header(d, "messageId")).ToList();
            Assert.Equal(ids.OrderBy(order.IndexOf), ids);
        }
    }

    [Fact]
    public async Task Messages_published_before_any_consumer_are_read_later()
    {
        await AddMessagesAsync(3);
        using (var publisher = Publisher())
        {
            // Nobody reads the topic yet: Kafka keeps the messages, so the relay marks them published.
            Assert.Equal(3, await Relay(publisher).RelayPendingAsync(CancellationToken.None));
        }

        Assert.All(await PendingOrPublishedAsync(), m => Assert.NotNull(m.PublishedAtUtc));
        Assert.Equal(3, (await ConsumeAsync(expected: 3)).Count);
    }

    private KafkaOutboxPublisher Publisher() =>
        new(_kafka.BootstrapServers, _topics, TimeSpan.FromSeconds(10), NullLogger<KafkaOutboxPublisher>.Instance);

    /// <summary>Lets the test start a purchase activity and the publisher start its producer span.</summary>
    private static ActivityListener ListenTo(params string[] sourceNames)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => sourceNames.Contains(source.Name),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private OutboxRelay Relay(IOutboxPublisher publisher, OutboxOptions? options = null)
    {
        var services = new ServiceCollection()
            .AddScoped(_ => new BookingDbContext(_options))
            .BuildServiceProvider();

        return new OutboxRelay(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            options ?? new OutboxOptions { PublishTimeout = TimeSpan.FromSeconds(10) },
            NullLogger<OutboxRelay>.Instance);
    }

    private async Task<Domain.Purchases.PurchaseSession> SessionAsync(Guid eventId, IEnumerable<Guid> seats)
    {
        var purchase = _data.Purchase(eventId, seats);
        await _sessions.SaveAsync(purchase, CancellationToken.None);
        return purchase;
    }

    private async Task<ConfirmPurchaseResult> PayAsync(Guid purchaseId, PaymentCallStatus capture)
    {
        await using var db = new BookingDbContext(_options);
        var handler = new ConfirmPurchaseHandler(
            _sessions,
            new PostgresPurchaseSaleRepository(db),
            new InMemoryVenueSeatCatalog(),
            new InMemorySeatLockStore(),
            new NoCache(),
            new PostgresTicketSoldOutbox(db),
            new StubPaymentGateway { CaptureStatus = capture },
            new PaymentOptions(),
            NullLogger<ConfirmPurchaseHandler>.Instance);

        return await handler.HandleAsync(new ConfirmPurchaseCommand(purchaseId, Guid.NewGuid()), CancellationToken.None);
    }

    private async Task AddMessagesAsync(int count)
    {
        var start = DateTime.UtcNow.AddMinutes(-1);
        await using var db = new BookingDbContext(_options);
        for (var i = 0; i < count; i++)
        {
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                Type = PostgresTicketSoldOutbox.TicketSoldType,
                OccurredAtUtc = start.AddMilliseconds(i),
                Payload = $$"""{"ticketCode":"TK-{{i}}"}""",
                PartitionKey = $"event-{i % 5}"
            });
        }

        await db.SaveChangesAsync();
    }

    private async Task<List<OutboxMessage>> PendingOrPublishedAsync()
    {
        await using var db = new BookingDbContext(_options);
        return await db.OutboxMessages.AsNoTracking().ToListAsync();
    }

    private async Task<List<(string MessageId, string? Key, JsonElement Data)>> ConsumeAsync(int expected)
    {
        var delivered = new List<(string, string?, JsonElement)>();
        foreach (var result in await _kafka.ConsumeAsync(Topic, expected))
        {
            var messageId = KafkaFixture.Header(result, "messageId");
            var envelope = JsonDocument.Parse(result.Message.Value).RootElement;
            Assert.Equal(messageId, envelope.GetProperty("messageId").GetString());
            delivered.Add((messageId, result.Message.Key, envelope.GetProperty("data").Clone()));
        }

        return delivered;
    }
}
