using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BookingService.Api.Tests;

/// <summary>
/// Covers GET /purchase over HTTP: the front resumes the purchase of its cookie after a reload, and without a
/// live purchase it gets 401 SESSION_EXPIRED in the common error format.
/// </summary>
public sealed class GetPurchaseTests
{
    // The in-memory fallback's dummy event, whose seats the in-memory repository already has.
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Without_a_purchase_cookie_it_is_401_SESSION_EXPIRED()
    {
        using var host = new InMemoryHost();

        var response = await host.CreateClient().GetAsync("/purchase");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("SESSION_EXPIRED", body.RootElement.GetProperty("statusCode").GetString());
        Assert.Matches("^[0-9a-f]{32}$", body.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task After_starting_a_purchase_and_holding_a_seat_it_returns_the_purchase_with_that_seat()
    {
        using var host = new InMemoryHost();
        var client = host.CreateClient();
        var started = await client.PostAsJsonAsync("/purchase", new
        {
            eventId = EventId,
            name = "Ada Lovelace",
            email = "ada@example.com"
        });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        using var startedBody = JsonDocument.Parse(await started.Content.ReadAsStringAsync());
        var purchaseId = startedBody.RootElement.GetProperty("purchaseId").GetGuid();
        var expiresAt = startedBody.RootElement.GetProperty("expiresAt").GetDateTime();
        var purchaseCookie = started.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        var seatId = await FirstSeatIdAsync(host);
        using var reserve = new HttpRequestMessage(HttpMethod.Post, $"/events/{EventId}/tickets/{seatId}/reserve");
        reserve.Headers.Add("Cookie", purchaseCookie);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(reserve)).StatusCode);

        using var get = new HttpRequestMessage(HttpMethod.Get, "/purchase");
        get.Headers.Add("Cookie", purchaseCookie);
        var response = await client.SendAsync(get);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(purchaseId, body.RootElement.GetProperty("purchaseId").GetGuid());
        Assert.Equal(EventId, body.RootElement.GetProperty("eventId").GetGuid());
        Assert.Equal(expiresAt, body.RootElement.GetProperty("expiresAt").GetDateTime());
        Assert.Equal(
            [seatId],
            body.RootElement.GetProperty("heldSeatIds").EnumerateArray().Select(id => id.GetGuid()));
    }

    private static async Task<Guid> FirstSeatIdAsync(InMemoryHost host)
    {
        using var scope = host.Services.CreateScope();
        var seats = scope.ServiceProvider.GetRequiredService<IEventSeatRepository>();
        return (await seats.GetByEventAsync(EventId, CancellationToken.None)).First().Id;
    }

    private sealed class InMemoryHost : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development, and no connection strings: the in-memory stores, as in SalesWindowTests.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = null,
                    ["ConnectionStrings:Redis"] = null
                }));
        }
    }
}
