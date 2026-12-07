using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.Commands;
using BookingService.Application.Purchases;
using BookingService.Infrastructure.Caching;
using BookingService.Infrastructure.EventService;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Payments;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.VenueService;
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

    // Each request of the initial load of events; a failed load is retried as a whole.
    private static readonly TimeSpan EventServiceTimeout = TimeSpan.FromSeconds(10);

    // Each request to VenueService or Auth while building inventories; a failed sync is retried as a whole.
    private static readonly TimeSpan VenueServiceTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Registers infrastructure services. If a PostgreSQL connection string ("DefaultConnection")
    /// is configured, it registers EF Core with Postgres repositories. Otherwise, it falls back
    /// to in-memory stores for isolated testing without a live database.
    /// Likewise, a Redis connection string ("Redis") enables the Redis purchase sessions, seat locks,
    /// idempotency store and event seats cache; without it, sessions and seat locks are kept in memory
    /// and nothing is cached.
    /// With PostgreSQL, the purchase sale repository and the <c>ticketSold</c> outbox are registered too, and a
    /// Kafka connection string ("Kafka", the bootstrap servers) adds the relay that publishes the outbox and the
    /// consumer that copies EventService's <c>events.lifecycle</c> into the events table.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration? configuration = null)
    {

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
            AddEventLifecycleConsumer(services, configuration!);
            AddEventInventorySync(services, configuration!);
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
            services.AddSingleton<IEventSeatsCache, RedisEventSeatsCache>();
        }
        else
        {
            services.AddSingleton<IPurchaseSessionStore, InMemoryPurchaseSessionStore>();
            services.AddSingleton<IEventSeatLockStore>(_ => new InMemorySeatLockStore());
            services.AddSingleton<IEventSeatsCache, NoCache>();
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

    /// <summary>
    /// Registers the consumer of EventService's <c>events.lifecycle</c> when <c>ConnectionStrings:Kafka</c> is set;
    /// without it nothing is consumed and the events table is not fed. The consumer loads the current state from
    /// EventService's public endpoints first, so <c>EventService:BaseUrl</c> is then required.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <c>EventService:BaseUrl</c> is missing or not an absolute http(s) URL, <c>EventLifecycle:Topic</c> is not a
    /// valid Kafka topic name, or <c>EventLifecycle:GroupId</c> is empty.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <c>EventLifecycle:RetryDelay</c> is not positive or does not fit in a delay's milliseconds.
    /// </exception>
    private static void AddEventLifecycleConsumer(IServiceCollection services, IConfiguration configuration)
    {
        var kafkaBootstrapServers = configuration.GetConnectionString("Kafka");
        if (string.IsNullOrWhiteSpace(kafkaBootstrapServers))
        {
            return;
        }

        var eventServiceUrl = configuration["EventService:BaseUrl"];
        if (!Uri.TryCreate(eventServiceUrl, UriKind.Absolute, out var baseUrl)
            || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                "EventService:BaseUrl must be an absolute http or https URL when ConnectionStrings:Kafka is set "
                + $"(the events.lifecycle consumer loads the current events from it), not '{eventServiceUrl}'.",
                "EventService:BaseUrl");
        }

        var options = configuration.GetSection("EventLifecycle").Get<EventLifecycleOptions>() ?? new EventLifecycleOptions();
        if (string.IsNullOrEmpty(options.Topic)
            || options.Topic.Length > MaxTopicNameLength
            || options.Topic is "." or ".."
            || !options.Topic.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new ArgumentException(
                $"EventLifecycle:Topic must be 1 to {MaxTopicNameLength} ASCII letters, digits, '.', '_' or '-'.",
                "EventLifecycle:Topic");
        }

        if (string.IsNullOrWhiteSpace(options.GroupId))
        {
            throw new ArgumentException("EventLifecycle:GroupId must not be empty.", "EventLifecycle:GroupId");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.RetryDelay, TimeSpan.Zero, "EventLifecycle:RetryDelay");
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.RetryDelay, TimeSpan.FromMilliseconds(int.MaxValue), "EventLifecycle:RetryDelay");

        services.AddScoped<PostgresEventReplica>();
        services.AddHttpClient<EventServiceClient>(client =>
        {
            // With a trailing slash, the relative api/v1/events keeps a path prefix such as a gateway's.
            client.BaseAddress = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
            client.Timeout = EventServiceTimeout;
        });
        services.AddHostedService(sp => new EventLifecycleConsumer(
            kafkaBootstrapServers,
            options,
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ILogger<EventLifecycleConsumer>>(),
            sp.GetService<EventInventorySync>()));
    }

    /// <summary>
    /// Registers the building of event inventories from VenueService's seat maps when <c>VenueService:BaseUrl</c> is
    /// set; without it no inventory is built and event seats are only what is already stored. VenueService's map
    /// needs a partner token, so <c>Auth:BaseUrl</c>, <c>Auth:Username</c> and <c>Auth:Password</c> are then required.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A base URL is not an absolute http(s) URL, or the Auth username or password is missing.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><c>VenueService:SyncInterval</c> is not positive.</exception>
    private static void AddEventInventorySync(IServiceCollection services, IConfiguration configuration)
    {
        var venueService = configuration.GetSection("VenueService").Get<VenueServiceOptions>();
        if (string.IsNullOrWhiteSpace(venueService?.BaseUrl))
        {
            return;
        }

        var venueServiceUrl = BaseAddressOf(venueService.BaseUrl, "VenueService:BaseUrl");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(venueService.SyncInterval, TimeSpan.Zero, "VenueService:SyncInterval");
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            venueService.SyncInterval, TimeSpan.FromMilliseconds(int.MaxValue), "VenueService:SyncInterval");

        var auth = configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
        var authUrl = BaseAddressOf(auth.BaseUrl, "Auth:BaseUrl");
        if (string.IsNullOrWhiteSpace(auth.Username) || string.IsNullOrEmpty(auth.Password))
        {
            throw new ArgumentException(
                "Auth:Username and Auth:Password (Booking's partner account) are required when VenueService:BaseUrl is set.",
                "Auth");
        }

        services.AddSingleton(venueService);
        services.AddSingleton(auth);
        services.AddSingleton<AuthTokenProvider>();
        services.AddTransient<AuthTokenHandler>();
        services.AddHttpClient(AuthTokenProvider.HttpClientName, client =>
        {
            client.BaseAddress = authUrl;
            client.Timeout = VenueServiceTimeout;
        });
        services.AddHttpClient<IVenueSeatMap, VenueServiceClient>(client =>
        {
            client.BaseAddress = venueServiceUrl;
            client.Timeout = VenueServiceTimeout;
        }).AddHttpMessageHandler<AuthTokenHandler>();

        services.AddScoped<IEventInventoryStore, PostgresEventInventoryStore>();
        services.AddScoped<SyncEventInventoriesHandler>();
        services.AddSingleton<EventInventorySync>();
        services.AddHostedService(sp => sp.GetRequiredService<EventInventorySync>());
    }

    /// <summary>
    /// <paramref name="url"/> as an HttpClient base address: absolute http(s), with a trailing slash so that relative
    /// paths keep a path prefix such as a gateway's.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not an absolute http or https URL.</exception>
    private static Uri BaseAddressOf(string? url, string key)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"{key} must be an absolute http or https URL, not '{url}'.", key);
        }

        return uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }
}
