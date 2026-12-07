using BookingService.Application.Abstractions;
using BookingService.Infrastructure.EventService;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.VenueService;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BookingService.Infrastructure.Tests;

public class InfrastructureRegistrationTests
{
    private const string Postgres = "Host=localhost;Port=1;Database=x;Username=x;Password=x";
    private const string Kafka = "localhost:1";
    private const string EventService = "http://event-service.test/";

    [Fact]
    public void Postgres_and_Kafka_register_the_sale_the_outbox_and_the_relay()
    {
        var services = Register(new()
        {
            ["ConnectionStrings:DefaultConnection"] = Postgres,
            ["ConnectionStrings:Kafka"] = Kafka,
            ["EventService:BaseUrl"] = EventService,
            ["Outbox:PollInterval"] = "00:00:02",
            ["Kafka:TopicPrefix"] = "custom."
        });

        Assert.Contains(services, d => d.ServiceType == typeof(IPurchaseSaleRepository)
            && d.ImplementationType == typeof(PostgresPurchaseSaleRepository));
        Assert.Contains(services, d => d.ServiceType == typeof(ITicketSoldOutbox)
            && d.ImplementationType == typeof(PostgresTicketSoldOutbox));
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService)
            && d.ImplementationType == typeof(OutboxRelay));

        using var provider = services.BuildServiceProvider();
        Assert.Equal(TimeSpan.FromSeconds(2), provider.GetRequiredService<OutboxOptions>().PollInterval);
        Assert.Equal(100, provider.GetRequiredService<OutboxOptions>().BatchSize);
        Assert.IsType<KafkaOutboxPublisher>(provider.GetRequiredService<IOutboxPublisher>());
    }

    [Fact]
    public void Without_Kafka_the_outbox_is_written_but_no_relay_runs()
    {
        var services = Register(new() { ["ConnectionStrings:DefaultConnection"] = Postgres });

        Assert.Contains(services, d => d.ServiceType == typeof(ITicketSoldOutbox));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(OutboxRelay));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IOutboxPublisher));
    }

    [Fact]
    public void Without_Postgres_there_is_no_outbox_and_no_relay_even_with_Kafka()
    {
        var services = Register(new() { ["ConnectionStrings:Kafka"] = Kafka });

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ITicketSoldOutbox));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(OutboxRelay));
    }

    // Kafka topic names are at most 249 characters, and the prefix is followed by "ticketSold" (10).
    private static readonly string LongestTopicPrefix = new('a', 249 - 10);

    public static TheoryData<string, string> InvalidRelayOptions => new()
    {
        { "Outbox:PollInterval", "00:00:00" },
        { "Outbox:PollInterval", "-00:00:01" },
        { "Outbox:BatchSize", "0" },
        { "Outbox:BatchSize", "-1" },
        { "Outbox:PublishTimeout", "00:00:00" },
        // Above int.MaxValue milliseconds (about 24.8 days).
        { "Outbox:PublishTimeout", "30.00:00:00" },
        { "Kafka:TopicPrefix", "booking events." },
        { "Kafka:TopicPrefix", "booking/" },
        { "Kafka:TopicPrefix", "réservas." },
        { "Kafka:TopicPrefix", LongestTopicPrefix + "a" }
    };

    public static TheoryData<string, string> LimitRelayOptions => new()
    {
        { "Outbox:PublishTimeout", TimeSpan.FromMilliseconds(int.MaxValue).ToString() },
        { "Outbox:PublishTimeout", "00:00:00.001" },
        { "Outbox:BatchSize", "1" },
        { "Kafka:TopicPrefix", LongestTopicPrefix },
        { "Kafka:TopicPrefix", "" },
        { "Kafka:TopicPrefix", "Booking_events-v2." }
    };

    [Theory]
    [MemberData(nameof(LimitRelayOptions))]
    public void Relay_options_at_their_limits_are_accepted(string key, string value)
    {
        var services = Register(new()
        {
            ["ConnectionStrings:DefaultConnection"] = Postgres,
            ["ConnectionStrings:Kafka"] = Kafka,
            ["EventService:BaseUrl"] = EventService,
            [key] = value
        });

        using var provider = services.BuildServiceProvider();
        Assert.IsType<KafkaOutboxPublisher>(provider.GetRequiredService<IOutboxPublisher>());
    }

    [Theory]
    [MemberData(nameof(InvalidRelayOptions))]
    public void Invalid_relay_options_fail_at_startup(string key, string value)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() => Register(new()
        {
            ["ConnectionStrings:DefaultConnection"] = Postgres,
            ["ConnectionStrings:Kafka"] = Kafka,
            ["EventService:BaseUrl"] = EventService,
            [key] = value
        }));

        Assert.Contains(key, exception.Message);
    }

    [Fact]
    public void Postgres_and_Kafka_register_the_events_lifecycle_consumer()
    {
        var services = Register(new()
        {
            ["ConnectionStrings:DefaultConnection"] = Postgres,
            ["ConnectionStrings:Kafka"] = Kafka,
            ["EventService:BaseUrl"] = EventService
        });

        using var provider = services.BuildServiceProvider();
        Assert.Single(provider.GetServices<IHostedService>().OfType<EventLifecycleConsumer>());
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<EventServiceClient>());
        Assert.Contains(services, d => d.ServiceType == typeof(PostgresEventReplica)
            && d.Lifetime == ServiceLifetime.Scoped);
    }

    [Fact]
    public void Without_Kafka_nothing_is_consumed_and_EventService_is_not_needed()
    {
        var services = Register(new() { ["ConnectionStrings:DefaultConnection"] = Postgres });

        using var provider = services.BuildServiceProvider();
        Assert.Empty(provider.GetServices<IHostedService>().OfType<EventLifecycleConsumer>());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(EventServiceClient));
    }

    [Fact]
    public void Without_Postgres_nothing_is_consumed_even_with_Kafka()
    {
        var services = Register(new() { ["ConnectionStrings:Kafka"] = Kafka });

        using var provider = services.BuildServiceProvider();
        Assert.Empty(provider.GetServices<IHostedService>().OfType<EventLifecycleConsumer>());
    }

    public static TheoryData<string?> InvalidEventServiceUrls => new()
    {
        null,
        "",
        "event-service",
        "/api/v1/events",
        "ftp://event-service.test/"
    };

    [Theory]
    [MemberData(nameof(InvalidEventServiceUrls))]
    public void With_Kafka_a_missing_or_invalid_EventService_url_fails_at_startup(string? url)
    {
        var exception = Assert.Throws<ArgumentException>(() => Register(new()
        {
            ["ConnectionStrings:DefaultConnection"] = Postgres,
            ["ConnectionStrings:Kafka"] = Kafka,
            ["EventService:BaseUrl"] = url
        }));

        Assert.Equal("EventService:BaseUrl", exception.ParamName);
    }

    public static TheoryData<string, string> InvalidConsumerOptions => new()
    {
        { "EventLifecycle:Topic", "events lifecycle" },
        { "EventLifecycle:Topic", "events/lifecycle" },
        { "EventLifecycle:Topic", ".." },
        { "EventLifecycle:Topic", new string('a', 250) },
        { "EventLifecycle:GroupId", " " },
        { "EventLifecycle:RetryDelay", "00:00:00" },
        { "EventLifecycle:RetryDelay", "-00:00:01" },
        // Above int.MaxValue milliseconds (about 24.8 days).
        { "EventLifecycle:RetryDelay", "30.00:00:00" }
    };

    [Theory]
    [MemberData(nameof(InvalidConsumerOptions))]
    public void Invalid_consumer_options_fail_at_startup(string key, string value)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() => Register(new()
        {
            ["ConnectionStrings:DefaultConnection"] = Postgres,
            ["ConnectionStrings:Kafka"] = Kafka,
            ["EventService:BaseUrl"] = EventService,
            [key] = value
        }));

        Assert.Contains(key, exception.Message);
    }

    [Fact]
    public void VenueService_registers_the_inventory_sync_with_Auth()
    {
        var services = Register(VenueSettings());

        Assert.Contains(services, d => d.ServiceType == typeof(IEventInventoryStore));
        Assert.Contains(services, d => d.ServiceType == typeof(EventInventorySync));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<VenueServiceClient>(provider.GetRequiredService<IVenueSeatMap>());
    }

    [Fact]
    public void Without_VenueService_no_inventory_is_built()
    {
        var settings = VenueSettings();
        settings.Remove("VenueService:BaseUrl");

        var services = Register(settings);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IVenueSeatMap));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(EventInventorySync));
    }

    [Theory]
    [InlineData("VenueService:BaseUrl", "venues.test")]
    [InlineData("Auth:BaseUrl", null)]
    [InlineData("Auth:Username", null)]
    [InlineData("Auth:Password", "")]
    [InlineData("VenueService:SyncInterval", "00:00:00")]
    public void VenueService_without_valid_Auth_or_options_fails_at_startup(string key, string? value)
    {
        var settings = VenueSettings();
        settings[key] = value;

        Assert.ThrowsAny<ArgumentException>(() => Register(settings));
    }

    private static Dictionary<string, string?> VenueSettings() => new()
    {
        ["ConnectionStrings:DefaultConnection"] = Postgres,
        ["VenueService:BaseUrl"] = "http://venues.test/api",
        ["Auth:BaseUrl"] = "http://auth.test",
        ["Auth:Username"] = "booking",
        ["Auth:Password"] = "s3cret"
    };

    private static ServiceCollection Register(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(configuration);
        return services;
    }
}
