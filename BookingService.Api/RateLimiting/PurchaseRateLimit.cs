using System.Globalization;
using System.Threading.RateLimiting;
using BookingService.Api.Middleware;

namespace BookingService.Api.RateLimiting;

/// <summary>
/// Per-IP limit on <c>POST /purchase</c>. <c>Purchase:MaxSeats</c> caps the seats of one purchase, but without
/// this a single client could open purchases until it holds a whole event. The client IP is the one
/// <c>UseForwardedHeaders</c> leaves in <c>RemoteIpAddress</c>, so behind the gateway it is the fan's, not Traefik's.
/// </summary>
public static class PurchaseRateLimit
{
    public const string PolicyName = "purchase";

    /// <summary>
    /// Registers the rate limiter with the <see cref="PolicyName"/> policy, read from <c>RateLimit:Purchase</c>.
    /// The counters live in this instance's memory: with several instances, a client gets the limit once per
    /// instance it reaches.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <c>RateLimit:Purchase:PermitLimit</c> or <c>RateLimit:Purchase:Window</c> is not positive.
    /// </exception>
    public static IServiceCollection AddPurchaseRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("RateLimit:Purchase").Get<PurchaseRateLimitOptions>()
            ?? new PurchaseRateLimitOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.PermitLimit, "RateLimit:Purchase:PermitLimit");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Window, TimeSpan.Zero, "RateLimit:Purchase:Window");

        return services.AddRateLimiter(limiter =>
        {
            limiter.AddPolicy(PolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                // Null only on servers that do not report it (TestServer): those requests share one counter.
                context.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.PermitLimit,
                    Window = options.Window,
                    QueueLimit = 0
                }));

            limiter.OnRejected = (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                return new ValueTask(ApiErrors.TooManyRequests().ExecuteAsync(context.HttpContext));
            };
        });
    }

    private sealed class PurchaseRateLimitOptions
    {
        /// <summary>
        /// Purchases one IP may start per window (<c>RateLimit:Purchase:PermitLimit</c>).
        /// </summary>
        public int PermitLimit { get; init; } = 10;

        /// <summary>
        /// Length of the fixed window (<c>RateLimit:Purchase:Window</c>).
        /// </summary>
        public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(1);
    }
}
