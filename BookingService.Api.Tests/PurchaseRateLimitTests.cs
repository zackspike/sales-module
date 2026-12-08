using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BookingService.Api.Tests;

/// <summary>
/// Covers the per-IP limit on POST /purchase: the client IP comes from X-Forwarded-For only when the request
/// arrives from the gateway's network, and a client over the limit gets 429 in the common error format.
/// </summary>
public sealed class PurchaseRateLimitTests
{
    private const int PermitLimit = 2;

    // TestServer reports no remote address; this header sets it, as Kestrel would from the TCP connection.
    private const string RemoteAddressHeader = "X-Test-Remote-Address";
    private const string Traefik = "10.0.0.2";

    [Fact]
    public async Task Requests_over_the_limit_from_one_ip_get_429_and_another_ip_is_not_affected()
    {
        using var host = new LimitedHost();
        var client = host.CreateClient();

        for (var i = 0; i < PermitLimit; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await StartPurchaseAsync(client, Traefik, "203.0.113.10")).StatusCode);
        }

        var rejected = await StartPurchaseAsync(client, Traefik, "203.0.113.10");
        using var body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("TOO_MANY_REQUESTS", body.RootElement.GetProperty("statusCode").GetString());
        Assert.Matches("^[0-9a-f]{32}$", body.RootElement.GetProperty("traceId").GetString());
        Assert.True(rejected.Headers.RetryAfter?.Delta > TimeSpan.Zero);

        Assert.Equal(HttpStatusCode.Created, (await StartPurchaseAsync(client, Traefik, "203.0.113.20")).StatusCode);
    }

    [Fact]
    public async Task Only_POST_purchase_is_limited()
    {
        using var host = new LimitedHost();
        var client = host.CreateClient();
        for (var i = 0; i <= PermitLimit; i++)
        {
            await StartPurchaseAsync(client, Traefik, "203.0.113.10");
        }

        using var reserve = new HttpRequestMessage(
            HttpMethod.Post,
            "/events/11111111-1111-1111-1111-111111111111/tickets/22222222-2222-2222-2222-222222222222/reserve");
        reserve.Headers.Add(RemoteAddressHeader, Traefik);
        reserve.Headers.Add("X-Forwarded-For", "203.0.113.10");

        // No purchase cookie: the handler answers SESSION_EXPIRED, not the limiter.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(reserve)).StatusCode);
    }

    [Fact]
    public async Task X_Forwarded_For_from_outside_the_gateway_network_is_ignored()
    {
        using var host = new LimitedHost();
        var client = host.CreateClient();

        // A client reaching Booking directly cannot dodge the limit by sending a new address each time.
        for (var i = 0; i < PermitLimit; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await StartPurchaseAsync(client, "198.51.100.7", $"203.0.113.{i}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await StartPurchaseAsync(client, "198.51.100.7", "203.0.113.99")).StatusCode);
    }

    private static Task<HttpResponseMessage> StartPurchaseAsync(HttpClient client, string remoteAddress, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/purchase")
        {
            Content = JsonContent.Create(new
            {
                // The in-memory fallback's dummy event: always on sale, so under the limit the purchase starts.
                eventId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                name = "Ada Lovelace",
                email = "ada@example.com"
            })
        };
        request.Headers.Add(RemoteAddressHeader, remoteAddress);
        request.Headers.Add("X-Forwarded-For", forwardedFor);

        return client.SendAsync(request);
    }

    private sealed class LimitedHost : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development, and no connection strings: the in-memory stores, as in TracingTests.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = null,
                    ["ConnectionStrings:Redis"] = null
                }));
            // UseSetting, not ConfigureAppConfiguration: Program.cs reads these before Build, when only the
            // host settings have been applied.
            builder.UseSetting("RateLimit:Purchase:PermitLimit", PermitLimit.ToString());
            // Long enough that the window never rolls over during a test.
            builder.UseSetting("RateLimit:Purchase:Window", "01:00:00");
            builder.UseSetting("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/24");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, RemoteAddressFilter>());
        }
    }

    /// <summary>
    /// Runs before the Api's pipeline, so UseForwardedHeaders sees the address the test chose.
    /// </summary>
    private sealed class RemoteAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[RemoteAddressHeader], out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
