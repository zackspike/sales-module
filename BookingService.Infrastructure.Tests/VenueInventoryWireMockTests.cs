using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.Commands;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Infrastructure.Auth;
using BookingService.Infrastructure.Caching;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.VenueService;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public sealed class VenueInventoryWireMockFixture : IAsyncLifetime
{
    private const int WireMockPort = 8080;
    private readonly IContainer _container = new ContainerBuilder("wiremock/wiremock:latest")
        .WithResourceMapping(WireMockDirectory(), "/home/wiremock")
        .WithCommand("--global-response-templating", "--disable-gzip")
        .WithPortBinding(WireMockPort, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
            .ForPort(WireMockPort)
            .ForPath("/__admin/mappings")))
        .Build();

    public Uri BaseUrl { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        BaseUrl = new UriBuilder("http", _container.Hostname, _container.GetMappedPublicPort(WireMockPort)).Uri;
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    private static DirectoryInfo WireMockDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BookingService.slnx")))
            {
                return new DirectoryInfo(Path.Combine(directory.FullName, "wiremock"));
            }
        }

        throw new DirectoryNotFoundException("BookingService.slnx not found above the test output directory.");
    }
}

public class VenueInventoryWireMockTests(VenueInventoryWireMockFixture mock)
    : IClassFixture<VenueInventoryWireMockFixture>, IAsyncLifetime
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid VenueId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string PricedZone = "zone-a";
    private readonly HttpClient _admin = new() { BaseAddress = mock.BaseUrl };

    public async Task InitializeAsync()
    {
        (await _admin.PostAsync("__admin/scenarios/reset", null)).EnsureSuccessStatusCode();
        (await _admin.DeleteAsync("__admin/requests")).EnsureSuccessStatusCode();
    }

    public Task DisposeAsync()
    {
        _admin.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Published_event_uses_the_pinned_map_and_only_its_priced_zones()
    {
        var client = VenueClient();
        var @event = new Event(
            EventId,
            1,
            "Published",
            "Artist",
            VenueId,
            7,
            DateTime.UtcNow.AddDays(30),
            DateTime.UtcNow.AddDays(1),
            DateTime.UtcNow.AddDays(31),
            [new EventZone(PricedZone, "A", 500)]);

        var repository = new InMemoryEventSeatRepository();
        var handler = new BuildEventInventoryHandler(
            new SingleEventCatalog(@event),
            repository,
            client,
            new NoCache(),
            NullLogger<BuildEventInventoryHandler>.Instance);

        Assert.Equal(BuildEventInventoryStatus.Built, await handler.HandleAsync(EventId, CancellationToken.None));

        var seats = await repository.GetByEventAsync(EventId, CancellationToken.None);

        Assert.Equal(["seat-a-1", "seat-a-2"], seats.Select(seat => seat.VenueSeatId));
        Assert.Equal(["12", "2"], seats.Select(seat => seat.Label));
        Assert.Equal(["A", "A"], seats.Select(seat => seat.Row));
        Assert.Equal(
            new EventInventorySnapshot(EventId, VenueId, 7, PricedZone),
            await repository.GetInventorySnapshotAsync(EventId, CancellationToken.None));
        Assert.All(seats, seat => Assert.Equal(PricedZone, seat.ZoneId));
    }

    [Fact]
    public async Task Venue_401_triggers_one_relogin_before_the_map_request_is_retried()
    {
        await SetScenarioAsync("venue-map-failure", "Unauthorized");

        var map = await VenueClient().GetMapAsync(VenueId, 7, CancellationToken.None);
        var journal = await _admin.GetFromJsonAsync<JsonElement>("__admin/requests");
        var loginCalls = journal.GetProperty("requests").EnumerateArray()
            .Count(entry => entry.GetProperty("request").GetProperty("url").GetString() == "/auth/login");

        Assert.NotNull(map);
        Assert.Equal(2, loginCalls);
    }

    [Fact]
    public async Task Missing_map_returns_null_and_503_preserves_retry_after()
    {
        await SetScenarioAsync("venue-map-failure", "NotFound");
        Assert.Null(await VenueClient().GetMapAsync(VenueId, 7, CancellationToken.None));

        await SetScenarioAsync("venue-map-failure", "Unavailable");
        var exception = await Assert.ThrowsAsync<VenueServiceUnavailableException>(
            () => VenueClient().GetMapAsync(VenueId, 7, CancellationToken.None));

        Assert.Equal(TimeSpan.FromSeconds(30), exception.RetryAfter);
    }

    [Fact]
    public async Task Venue_timeout_is_classified_as_retryable()
    {
        await SetScenarioAsync("venue-map-failure", "Timeout");

        await Assert.ThrowsAsync<VenueServiceUnavailableException>(
            () => VenueClient(TimeSpan.FromMilliseconds(100)).GetMapAsync(VenueId, 7, CancellationToken.None));
    }

    private VenueServiceClient VenueClient(TimeSpan? timeout = null)
    {
        var authClient = new AuthClient(
            new HttpClient { BaseAddress = mock.BaseUrl, Timeout = TimeSpan.FromSeconds(2) },
            new AuthClientOptions(),
            NullLogger<AuthClient>.Instance);
        return new VenueServiceClient(
            new HttpClient { BaseAddress = mock.BaseUrl, Timeout = timeout ?? TimeSpan.FromSeconds(5) },
            new PartnerTokenProvider(authClient),
            NullLogger<VenueServiceClient>.Instance);
    }

    private async Task SetScenarioAsync(string scenario, string state) =>
        (await _admin.PutAsJsonAsync($"__admin/scenarios/{scenario}/state", new { state })).EnsureSuccessStatusCode();

    private sealed class SingleEventCatalog(Event @event) : IEventCatalog
    {
        public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken) =>
            Task.FromResult(eventId == @event.Id);

        public Task<Event?> FindAsync(Guid eventId, CancellationToken cancellationToken) =>
            Task.FromResult(eventId == @event.Id ? @event : null);

        public Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Event>>([@event]);
    }
}
