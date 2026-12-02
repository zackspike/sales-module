using BookingService.Application.Abstractions;
using BookingService.Infrastructure.Caching;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BookingService.Infrastructure;

public static class DependencyInjection
{
    private const int MaxTopicNameLength = 249;

    /// <summary>
    /// Registers infrastructure services. If a PostgreSQL connection string ("DefaultConnection")
    /// is configured, it registers EF Core with Postgres repositories. Otherwise, it falls back
    /// to in-memory stores for isolated testing without a live database.
    /// Likewise, a Redis connection string ("Redis") enables the Redis seat locks, idempotency store
    /// and event seats cache; without it, seat locks are kept in memory and nothing is cached.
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
            services.AddDbContext<BookingDbContext>(options =>
                options.UseNpgsql(connectionString));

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
            services.AddSingleton<IEventSeatLockStore, RedisSeatLockStore>();
            services.AddSingleton<IIdempotencyStore, RedisIdempotencyStore>();
            services.AddSingleton<IEventSeatsCache, RedisEventSeatsCache>();
        }
        else
        {
            services.AddSingleton<IEventSeatLockStore>(_ => new InMemorySeatLockStore());
            services.AddSingleton<NoCache>();
            services.AddSingleton<IIdempotencyStore>(sp => sp.GetRequiredService<NoCache>());
            services.AddSingleton<IEventSeatsCache>(sp => sp.GetRequiredService<NoCache>());
        }

        return services;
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
