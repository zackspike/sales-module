using Npgsql;
using OpenTelemetry.Trace;

namespace BookingService.Api.Observability;

/// <summary>
/// Registers the OpenTelemetry tracing pipeline. The SDK lives only in this project: Application
/// and Infrastructure stay framework-free and may only use <see cref="System.Diagnostics"/>.
/// </summary>
public static class ObservabilityExtensions
{
    /// <summary>
    /// Continues the trace Traefik starts and records the calls Booking makes to PostgreSQL, Redis
    /// and other services. Spans are exported only when OTEL_EXPORTER_OTLP_ENDPOINT is set.
    /// </summary>
    public static IServiceCollection AddObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOpenTelemetry().WithTracing(tracing =>
        {
            tracing
                .AddAspNetCoreInstrumentation(options =>
                    // Probes hit /health and /health/ready every few seconds. Compared by suffix because
                    // Traefik keeps the /booking prefix of the gateway (PathBase).
                    options.Filter = context => !IsProbe(context.Request.Path.Value))
                // Npgsql's own ActivitySource, not EF Core's, so a query is not recorded twice.
                .AddNpgsql()
                .AddHttpClientInstrumentation();

            // AddInfrastructure only registers IConnectionMultiplexer when Redis is configured, and
            // the instrumentation resolves it from the container.
            if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Redis")))
            {
                tracing.AddRedisInstrumentation();
            }

            // The SDK is registered either way: it is what creates the Activity whose trace id the
            // error responses and the logs report. Without an endpoint the spans are just dropped,
            // so `dotnet test` and `dotnet swagger tofile` need no collector.
            if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            {
                tracing.AddOtlpExporter();
            }
        });

        return services;
    }

    private static bool IsProbe(string? path) =>
        path is not null
        && (path.EndsWith("/health", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/health/ready", StringComparison.OrdinalIgnoreCase));
}
