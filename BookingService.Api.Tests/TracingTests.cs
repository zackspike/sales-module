using System.Diagnostics;
using System.Net;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

// The in-memory exporter listens to every Activity in the process, so a host of another test class running
// in parallel would add its server spans to the ones these tests count.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BookingService.Api.Tests;

/// <summary>
/// Covers the trace a request produces: the error response reports the W3C trace id of the
/// incoming traceparent, and the health probe is not recorded.
/// </summary>
public sealed class TracingTests
{
    private const string KnownTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string TraceParent = $"00-{KnownTraceId}-00f067aa0ba902b7-01";

    // The handler of this route asks IEventCatalog first, so the stub below turns it into the 500
    // that GlobalExceptionMiddleware answers with an ErrorResponse.
    private const string FailingRoute = "/events/11111111-1111-1111-1111-111111111111/tickets";

    [Fact]
    public async Task Error_response_reports_the_trace_id_of_the_incoming_traceparent()
    {
        using var host = new TracedHost();
        using var request = new HttpRequestMessage(HttpMethod.Get, FailingRoute);
        request.Headers.Add("traceparent", TraceParent);

        var response = await host.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(KnownTraceId, await ReadTraceIdAsync(response));
        // And the trace reported to the collector is that same one, so the id a user reports is
        // the id Tempo stores. Asserting on the exported span is what proves the Api registers the
        // instrumentation: TestServer creates an Activity on its own either way.
        Assert.Equal(KnownTraceId, ServerSpan(host).TraceId.ToString());
    }

    [Fact]
    public async Task Session_expired_error_reports_the_trace_id_of_the_incoming_traceparent()
    {
        using var host = new TracedHost();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/events/11111111-1111-1111-1111-111111111111/tickets/22222222-2222-2222-2222-222222222222/reserve");
        request.Headers.Add("traceparent", TraceParent);

        var response = await host.CreateClient().SendAsync(request);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("SESSION_EXPIRED", body.RootElement.GetProperty("statusCode").GetString());
        Assert.Equal(KnownTraceId, body.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task Error_response_reports_a_w3c_trace_id_without_an_incoming_traceparent()
    {
        using var host = new TracedHost();

        var response = await host.CreateClient().GetAsync(FailingRoute);

        var traceId = await ReadTraceIdAsync(response);
        // Not Kestrel's connection id ("0HN...:00000001"), which cannot be found in Tempo.
        Assert.Matches("^[0-9a-f]{32}$", traceId);
        Assert.Equal(ServerSpan(host).TraceId.ToString(), traceId);
    }

    [Fact]
    public async Task Health_probes_are_not_recorded()
    {
        using var host = new TracedHost();
        var client = host.CreateClient();

        var health = await client.GetAsync("/health");
        var ready = await client.GetAsync("/health/ready");
        await client.GetAsync(FailingRoute);

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        // The request that did get recorded, so an empty pipeline cannot pass this test.
        ServerSpan(host);
        Assert.DoesNotContain(host.Exported, activity => activity.DisplayName.Contains("health", StringComparison.OrdinalIgnoreCase));
    }

    private static Activity ServerSpan(TracedHost host)
    {
        // The server span ends, and is exported, just after TestServer hands the response to the client.
        SpinWait.SpinUntil(() => host.Exported.Count > 0, TimeSpan.FromSeconds(5));
        return Assert.Single(host.Exported, activity => activity.Kind == ActivityKind.Server);
    }

    private static async Task<string> ReadTraceIdAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("traceId").GetString()!;
    }

    /// <summary>
    /// The Api with an in-memory exporter added on top of AddObservability (the builder is
    /// additive) and a catalog that throws, so an error response can be inspected. With no
    /// connection strings the host takes the in-memory branches of AddInfrastructure.
    /// </summary>
    private sealed class TracedHost : WebApplicationFactory<Program>
    {
        public List<Activity> Exported { get; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development: the host must not load appsettings.Development.json, whose
            // connection strings would send it to PostgreSQL and Redis and run the dev-only
            // migration. The blanks below also cover ConnectionStrings__Redis, which CI exports.
            builder.UseEnvironment("Testing");
            // UseSetting, not ConfigureAppConfiguration: Program reads the connection strings while
            // it registers services, before the factory applies its configuration callbacks, so the
            // host would reach the real Redis and answer this test's route from its seat cache.
            builder.UseSetting("ConnectionStrings:DefaultConnection", "");
            builder.UseSetting("ConnectionStrings:Redis", "");

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IEventCatalog, ThrowingEventCatalog>();
                services.AddOpenTelemetry().WithTracing(tracing => tracing.AddInMemoryExporter(Exported));
            });
        }
    }

    private sealed class ThrowingEventCatalog : IEventCatalog
    {
        public Task<bool> ExistsAsync(Guid eventId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Catalog unavailable.");

        public Task<BookingService.Domain.Events.Event?> FindAsync(
            Guid eventId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Catalog unavailable.");

        public Task<IReadOnlyCollection<BookingService.Domain.Events.Event>> GetAllAsync(
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Catalog unavailable.");
    }
}
