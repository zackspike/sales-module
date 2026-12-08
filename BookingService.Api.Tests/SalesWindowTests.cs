using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BookingService.Api.Tests;

/// <summary>
/// Covers the sales window over HTTP: POST /purchase and reserve answer 409 SALES_NOT_OPEN or SALES_CLOSED
/// outside it, and POST /purchase answers 404 EVENT_NOT_FOUND for an unknown event, in the common error format.
/// </summary>
public sealed class SalesWindowTests
{
    // The in-memory fallback's dummy event, whose seats the in-memory repository already has.
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Purchase_for_an_unknown_event_is_404_EVENT_NOT_FOUND()
    {
        using var host = new WindowHost();

        var response = await StartPurchaseAsync(host.CreateClient(), Guid.NewGuid());

        await AssertErrorAsync(response, HttpStatusCode.NotFound, "EVENT_NOT_FOUND");
    }

    [Fact]
    public async Task Purchase_before_the_sales_window_is_409_SALES_NOT_OPEN()
    {
        using var host = new WindowHost();
        host.Catalog.SetWindow(EventId, DateTime.UtcNow.AddHours(1), DateTime.UtcNow.AddDays(1));

        var response = await StartPurchaseAsync(host.CreateClient(), EventId);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "SALES_NOT_OPEN");
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Purchase_after_the_sales_window_is_409_SALES_CLOSED()
    {
        using var host = new WindowHost();
        host.Catalog.SetWindow(EventId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddHours(-1));

        var response = await StartPurchaseAsync(host.CreateClient(), EventId);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "SALES_CLOSED");
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Reserve_after_the_sales_window_closes_is_409_SALES_CLOSED_even_for_a_purchase_started_in_time()
    {
        using var host = new WindowHost();
        var client = host.CreateClient();
        var started = await StartPurchaseAsync(client, EventId);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var purchaseCookie = started.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        // A seat that exists and is free: inside the window this reserve would hold it.
        var seatId = await FirstSeatIdAsync(host);
        host.Catalog.SetWindow(EventId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddSeconds(-1));
        using var reserve = new HttpRequestMessage(HttpMethod.Post, $"/events/{EventId}/tickets/{seatId}/reserve");
        reserve.Headers.Add("Cookie", purchaseCookie);

        await AssertErrorAsync(await client.SendAsync(reserve), HttpStatusCode.Conflict, "SALES_CLOSED");
    }

    private static async Task<Guid> FirstSeatIdAsync(WindowHost host)
    {
        using var scope = host.Services.CreateScope();
        var seats = scope.ServiceProvider.GetRequiredService<IEventSeatRepository>();
        return (await seats.GetByEventAsync(EventId, CancellationToken.None)).First().Id;
    }

    private static Task<HttpResponseMessage> StartPurchaseAsync(HttpClient client, Guid eventId) =>
        client.PostAsJsonAsync("/purchase", new
        {
            eventId,
            name = "Ada Lovelace",
            email = "ada@example.com"
        });

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string statusCode)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(statusCode, body.RootElement.GetProperty("statusCode").GetString());
        Assert.Matches("^[0-9a-f]{32}$", body.RootElement.GetProperty("traceId").GetString());
    }

    private sealed class WindowHost : WebApplicationFactory<Program>
    {
        public WindowCatalog Catalog { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development, and no connection strings: the in-memory stores, as in PurchaseRateLimitTests.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = null,
                    ["ConnectionStrings:Redis"] = null
                }));
            builder.ConfigureServices(services => services.AddSingleton<IEventCatalog>(Catalog));
        }
    }

    /// <summary>Knows only the dummy event, on sale until a test moves its sales window.</summary>
    private sealed class WindowCatalog : IEventCatalog
    {
        private readonly ConcurrentDictionary<Guid, Event> _events = new();

        public WindowCatalog()
        {
            SetWindow(EventId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        }

        public void SetWindow(Guid eventId, DateTime salesStartAtUtc, DateTime salesEndAtUtc) =>
            _events[eventId] = new Event(
                eventId,
                1,
                "Rock Fest 2026",
                "The Rockers",
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                1,
                salesEndAtUtc.AddHours(1),
                salesStartAtUtc,
                salesEndAtUtc,
                []);

        public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken) =>
            Task.FromResult(_events.ContainsKey(eventId));

        public Task<Event?> FindAsync(Guid eventId, CancellationToken cancellationToken) =>
            Task.FromResult(_events.GetValueOrDefault(eventId));

        public Task<IReadOnlyCollection<Event>> GetAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Event>>(_events.Values.ToArray());
    }
}
