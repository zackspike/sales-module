using BookingService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace BookingService.Api.Health;

/// <summary>
/// The readiness probe (<c>GET /health/ready</c>): answers 503 while a configured PostgreSQL or Redis is
/// unreachable, 200 otherwise. <c>GET /health</c> stays the liveness probe. Kafka is left out on purpose: while
/// the broker is down sales go on and their messages wait in the outbox, so it must not take Booking out of
/// rotation.
/// </summary>
public static class ReadinessChecks
{
    public const string Path = "/health/ready";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Registers a check per dependency, with the same conditions AddInfrastructure uses to register it; the
    /// in-memory fallbacks need none.
    /// </summary>
    public static IServiceCollection AddReadinessChecks(this IServiceCollection services, IConfiguration configuration)
    {
        var checks = services.AddHealthChecks();

        if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("DefaultConnection")))
        {
            checks.AddCheck<PostgresCheck>("postgresql", timeout: CheckTimeout);
        }

        if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Redis")))
        {
            checks.AddCheck<RedisCheck>("redis", timeout: CheckTimeout);
        }

        return services;
    }

    /// <summary>
    /// Maps the probe. The body has the overall status and one status per dependency: never connection strings
    /// or exception messages.
    /// </summary>
    public static IEndpointConventionBuilder MapReadiness(this IEndpointRouteBuilder app) =>
        app.MapHealthChecks(Path, new HealthCheckOptions
        {
            ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(new
            {
                status = report.Status.ToString(),
                checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString())
            })
        });

    private sealed class PostgresCheck(BookingDbContext db) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken) =>
            await db.Database.CanConnectAsync(cancellationToken) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }

    private sealed class RedisCheck(IConnectionMultiplexer redis) : IHealthCheck
    {
        // PingAsync throws while Redis is unreachable; the health check service turns that into Unhealthy.
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
        {
            await redis.GetDatabase().PingAsync();
            return HealthCheckResult.Healthy();
        }
    }
}
