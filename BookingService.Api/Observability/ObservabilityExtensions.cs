using BookingService.Application;
using BookingService.Infrastructure.Messaging;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace BookingService.Api.Observability;

/// <summary>
/// Registers the OpenTelemetry tracing and metrics pipelines. The SDK lives only in this project:
/// Application and Infrastructure stay framework-free and may only use <see cref="System.Diagnostics"/>.
/// </summary>
public static class ObservabilityExtensions
{
    /// <summary>
    /// Continues the trace Traefik starts, records the calls Booking makes to PostgreSQL, Redis
    /// and other services, and reports the built-in .NET meters. Nothing is exported unless
    /// OTEL_EXPORTER_OTLP_ENDPOINT is set.
    /// </summary>
    public static IServiceCollection AddObservability(this IServiceCollection services, IConfiguration configuration)
    {
        var exportsToCollector = !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        services.AddOpenTelemetry().WithTracing(tracing =>
        {
            tracing
                .AddAspNetCoreInstrumentation(options =>
                    // Probes hit /health and /health/ready every few seconds. Compared by suffix because
                    // Traefik keeps the /booking prefix of the gateway (PathBase).
                    options.Filter = context => !IsProbe(context.Request.Path.Value))
                // Npgsql's own ActivitySource, not EF Core's, so a query is not recorded twice.
                .AddNpgsql()
                .AddHttpClientInstrumentation()
                // The outbox relay's producer spans: they continue the purchase trace in the background.
                .AddSource(OutboxTelemetry.ActivitySourceName)
                // One span per use case, under the HTTP span, tagged with its result status.
                .AddSource(BookingTelemetry.Name);

            // AddInfrastructure only registers IConnectionMultiplexer when Redis is configured, and
            // the instrumentation resolves it from the container.
            if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Redis")))
            {
                tracing.AddRedisInstrumentation();
            }

            // The SDK is registered either way: it is what creates the Activity whose trace id the
            // error responses and the logs report. Without an endpoint the spans are just dropped,
            // so `dotnet test` and `dotnet swagger tofile` need no collector.
            if (exportsToCollector)
            {
                tracing.AddOtlpExporter();
            }
        })
        .WithMetrics(metrics =>
        {
            metrics
                // http.server.request.duration by http.route and http.response.status_code, active
                // requests and Kestrel connections. Unlike the tracing instrumentation this one has
                // no Filter, so the /health probes are measured too: one more low-cardinality route,
                // and one that doubles as an uptime signal.
                .AddAspNetCoreInstrumentation()
                // http.client.request.duration: the calls to Payment.
                .AddHttpClientInstrumentation()
                // Npgsql's metrics reporter is opt-in: connection pool and command duration.
                .AddNpgsqlInstrumentation()
                // GC, heap, thread pool and exceptions. Built into .NET, so no instrumentation package.
                .AddMeter("System.Runtime")
                // The booking flow's outcome counters (booking.*), labelled only by result status.
                .AddMeter(BookingTelemetry.Name)
                // Without a filter the SDK attaches no exemplar and a histogram bucket cannot open
                // its trace in Tempo. Trace-based is the specification's default.
                .SetExemplarFilter(ExemplarFilterType.TraceBased);

            // Default histogram buckets: the instruments carry the semantic conventions' advice, and
            // nothing yet shows the p95/p99 panels need finer ones. No counter of our own for
            // requests per second either: that is rate(http_server_request_duration_seconds_count[1m]).
            if (exportsToCollector)
            {
                metrics.AddOtlpExporter();
            }
        });

        return services;
    }

    private static bool IsProbe(string? path) =>
        path is not null
        && (path.EndsWith("/health", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/health/ready", StringComparison.OrdinalIgnoreCase));
}
