using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using BookingService.Infrastructure.Caching;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Payments;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BookingService.Infrastructure;

public static class DependencyInjection
{
    private const int MaxTopicNameLength = 249;

    // What a SQL command may wait beyond the capture budget, e.g. for the row locks of a sale whose capture is
    // still running.
    private static readonly TimeSpan CommandTimeoutSlack = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Registers infrastructure services. If a PostgreSQL connection string ("DefaultConnection")
    /// is configured, it registers EF Core with Postgres repositories. Otherwise, it falls back
    /// to in-memory stores for isolated testing without a live database.
    /// Likewise, a Redis connection string ("Redis") enables the Redis purchase sessions, seat locks,
    /// idempotency store and event seats cache; without it, sessions and seat locks are kept in memory
    /// and nothing is cached.
    /// With PostgreSQL, the purchase sale repository and the <c>ticketSold</c> outbox are registered too, and a
    /// Kafka connection string ("Kafka", the bootstrap servers) adds the relay that publishes the outbox.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration? configuration = null)
    {
        // Until VenueService is integrated, the venue seat catalog is served from the agreed test data.
        services.AddSingleton<IVenueSeatCatalog, InMemoryVenueSeatCatalog>();

        var connectionString = configuration?.GetConnectionString("DefaultConnection");

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddDbContext<BookingDbContext>((provider, options) =>
                options.UseNpgsql(connectionString, npgsql => npgsql.CommandTimeout(
                    CommandTimeoutSecondsOf(provider.GetService<PaymentOptions>() ?? new PaymentOptions()))));

            services.AddScoped<IEventCatalog, PostgresEventCatalog>();
            services.AddScoped<IEventSeatRepository, PostgresEventSeatRepository>();

            // Same scoped BookingDbContext: the outbox joins the sale's transaction (ADR-003).
            services.AddScoped<IPurchaseSaleRepository, PostgresPurchaseSaleRepository>();
            services.AddScoped<ITicketSoldOutbox, PostgresTicketSoldOutbox>();

            AddOutboxRelay(services, configuration!);
        }
        else
        {
            services.AddSingleton<IEventCatalog, InMemoryEventCatalog>();
            services.AddSingleton<IEventSeatRepository>(_ => new InMemoryEventSeatRepository(seedDefaultInventory: true));
        }

        var redisConnectionString = configuration?.GetConnectionString("Redis");

        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redisConnectionString);

                // Keep retrying in the background instead of failing for good when Redis is not
                // reachable at startup; operations fail fast until the connection is back.
                options.AbortOnConnectFail = false;

                return ConnectionMultiplexer.Connect(options);
            });
            services.AddSingleton<IPurchaseSessionStore, RedisPurchaseSessionStore>();
            services.AddSingleton<IEventSeatLockStore, RedisSeatLockStore>();
            services.AddSingleton<IIdempotencyStore, RedisIdempotencyStore>();
            services.AddSingleton<IEventSeatsCache, RedisEventSeatsCache>();
        }
        else
        {
            services.AddSingleton<IPurchaseSessionStore, InMemoryPurchaseSessionStore>();
            services.AddSingleton<IEventSeatLockStore>(_ => new InMemorySeatLockStore());
            services.AddSingleton<NoCache>();
            services.AddSingleton<IIdempotencyStore>(sp => sp.GetRequiredService<NoCache>());
            services.AddSingleton<IEventSeatsCache>(sp => sp.GetRequiredService<NoCache>());
        }

        AddPaymentGateway(services, configuration);

        return services;
    }

    /// <summary>
    /// Command timeout of <see cref="BookingDbContext"/> (decision 15): a little longer than the whole capture
    /// budget (<see cref="PaymentOptions.PaymentMargin"/>, every capture attempt). While a sale waits for Payment
    /// its transaction keeps the seat rows locked; a concurrent sale of those seats waits for them instead of
    /// failing before the capture can end, and no command waits much longer than the call to Payment.
    /// </summary>
    private static int CommandTimeoutSecondsOf(PaymentOptions payment) =>
        (int)Math.Ceiling((payment.PaymentMargin + CommandTimeoutSlack).TotalSeconds);

    /// <summary>
    /// Registers the HTTP client of Payment when <c>Payment:BaseUrl</c> is set. Without it there is no
    /// <see cref="IPaymentGateway"/>: payment is never faked, so a missing URL cannot turn into purchases that
    /// nobody charged. The capture timeout and attempts come from the <see cref="PaymentOptions"/> that
    /// <c>AddApplication</c> registers, the same values the payment margin uses.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <c>Payment:BaseUrl</c> is not an absolute http(s) URL, or <c>Payment:InitTimeout</c> is not positive.
    /// </exception>
    private static void AddPaymentGateway(IServiceCollection services, IConfiguration? configuration)
    {
        var options = configuration?.GetSection("Payment").Get<PaymentClientOptions>();
        if (string.IsNullOrWhiteSpace(options?.BaseUrl))
        {
            return;
        }

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUrl)
            || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                $"Payment:BaseUrl must be an absolute http or https URL, not '{options.BaseUrl}'.",
                "Payment:BaseUrl");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.InitTimeout, TimeSpan.Zero, "Payment:InitTimeout");

        services.AddSingleton(options);
        services.TryAddSingleton(new PaymentOptions());
        services.AddHttpClient<IPaymentGateway, HttpPaymentGateway>(HttpPaymentGateway.HttpClientName, client =>
        {
            // With a trailing slash, the relative /init and /capture keep a path prefix such as /api/payments.
            client.BaseAddress = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");

            // Each call enforces its own timeout (Payment:InitTimeout, Payment:CaptureTimeout).
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
    }

    /// <summary>
    /// Registers the relay that publishes the outbox to Kafka when <c>ConnectionStrings:Kafka</c> is set.
    /// Without it nothing is published and the <c>ticketSold</c> messages wait in the outbox table.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <c>Outbox:PollInterval</c>, <c>Outbox:BatchSize</c> or <c>Outbox:PublishTimeout</c> is not positive, or
    /// <c>Outbox:PublishTimeout</c> does not fit in Kafka's milliseconds.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <c>Kafka:TopicPrefix</c> has characters Kafka does not allow in topic names, or makes them too long.
    /// </exception>
    private static void AddOutboxRelay(IServiceCollection services, IConfiguration configuration)
    {
        var kafkaBootstrapServers = configuration.GetConnectionString("Kafka");
        if (string.IsNullOrWhiteSpace(kafkaBootstrapServers))
        {
            return;
        }

        var outbox = configuration.GetSection("Outbox").Get<OutboxOptions>() ?? new OutboxOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(outbox.PollInterval, TimeSpan.Zero, "Outbox:PollInterval");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outbox.BatchSize, "Outbox:BatchSize");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(outbox.PublishTimeout, TimeSpan.Zero, "Outbox:PublishTimeout");
        // Kafka takes the timeout in whole milliseconds as an int.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            outbox.PublishTimeout, TimeSpan.FromMilliseconds(int.MaxValue), "Outbox:PublishTimeout");
        services.AddSingleton(outbox);

        var kafka = configuration.GetSection("Kafka").Get<KafkaOptions>() ?? new KafkaOptions();
        if (!kafka.TopicPrefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new ArgumentException(
                "Kafka:TopicPrefix may only contain ASCII letters, digits, '.', '_' and '-'.",
                "Kafka:TopicPrefix");
        }

        if (kafka.TopicPrefix.Length + PostgresTicketSoldOutbox.TicketSoldType.Length > MaxTopicNameLength)
        {
            throw new ArgumentException(
                $"Kafka:TopicPrefix makes topic names longer than the {MaxTopicNameLength} characters Kafka allows.",
                "Kafka:TopicPrefix");
        }

        services.AddSingleton<IOutboxPublisher>(sp => new KafkaOutboxPublisher(
            kafkaBootstrapServers,
            kafka,
            outbox.PublishTimeout,
            sp.GetRequiredService<ILogger<KafkaOutboxPublisher>>()));
        services.AddHostedService<OutboxRelay>();
    }
}
