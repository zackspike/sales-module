using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;

namespace BookingService.Api.Tests;

/// <summary>
/// Covers the metrics a request produces: the duration histogram Prometheus stores is labelled by
/// route template and status code, and the .NET runtime meter is reported as well.
/// </summary>
public sealed class MetricsTests
{
    private const string ServerDuration = "http.server.request.duration";

    // The in-memory store preloads this event, so the route answers without PostgreSQL.
    private const string SeatsRoute = "/events/11111111-1111-1111-1111-111111111111/tickets";

    [Fact]
    public async Task Request_duration_is_labelled_by_route_template_and_status_code()
    {
        using var host = new MeteredHost();

        var response = await host.CreateClient().GetAsync(SeatsRoute);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tags = Assert.Single(host.PointsOf(ServerDuration), point => point.ContainsKey("http.route"));
        // The template, which keeps the label low-cardinality: one series per route, not per event.
        Assert.Equal("/events/{eventId:guid}/tickets/", tags["http.route"]);
        Assert.Equal(200, tags["http.response.status_code"]);
    }

    [Fact]
    public async Task Runtime_metrics_are_reported()
    {
        using var host = new MeteredHost();

        await host.CreateClient().GetAsync(SeatsRoute);

        // .NET's own System.Runtime meter (dotnet.gc.*, dotnet.thread_pool.*, dotnet.exceptions).
        Assert.Contains(host.Collect(), metric => metric.Name.StartsWith("dotnet.", StringComparison.Ordinal));
    }

    /// <summary>
    /// The Api with an in-memory exporter added on top of AddObservability (the builder is
    /// additive). With no connection strings the host takes the in-memory branches of
    /// AddInfrastructure, so neither PostgreSQL nor Redis is needed.
    /// </summary>
    private sealed class MeteredHost : WebApplicationFactory<Program>
    {
        private readonly List<Metric> _exported = [];

        /// <summary>Flushes the reader and returns everything exported so far.</summary>
        public IReadOnlyList<Metric> Collect()
        {
            Services.GetRequiredService<MeterProvider>().ForceFlush();
            return [.. _exported];
        }

        /// <summary>
        /// The tags of every point of <paramref name="name"/>. The reader collects from the meters of
        /// the whole process, so callers match on tags instead of counting points.
        /// </summary>
        public IReadOnlyList<Dictionary<string, object?>> PointsOf(string name)
        {
            List<Dictionary<string, object?>> points = [];
            foreach (var metric in Collect().Where(metric => metric.Name == name))
            {
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    Dictionary<string, object?> tags = [];
                    foreach (var tag in point.Tags)
                    {
                        tags[tag.Key] = tag.Value;
                    }

                    points.Add(tags);
                }
            }

            return points;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development: the host must not load appsettings.Development.json, whose connection
            // strings would send it to PostgreSQL and Redis. The blanks below also cover
            // ConnectionStrings__Redis, which CI exports.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = null,
                    ["ConnectionStrings:Redis"] = null
                }));

            builder.ConfigureServices(services =>
                services.AddOpenTelemetry().WithMetrics(metrics => metrics.AddInMemoryExporter(_exported)));
        }
    }
}
