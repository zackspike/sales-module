namespace BookingService.Infrastructure.Auth;

public sealed class PartnerTokenProvider
{
    private static readonly TimeSpan MaximumRefreshMargin = TimeSpan.FromMinutes(2);
    private readonly AuthClient _authClient;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private CachedToken? _cachedToken;

    public PartnerTokenProvider(AuthClient authClient)
    {
        _authClient = authClient;
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (_cachedToken is { } cached && cached.RefreshAtUtc > DateTimeOffset.UtcNow)
        {
            return cached.Value;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_cachedToken is { } refreshed && refreshed.RefreshAtUtc > DateTimeOffset.UtcNow)
            {
                return refreshed.Value;
            }

            var token = await _authClient.LoginAsync(cancellationToken);
            var lifetime = TimeSpan.FromSeconds(token.ExpiresInSeconds);
            var margin = TimeSpan.FromTicks(Math.Min(MaximumRefreshMargin.Ticks, lifetime.Ticks / 10));
            _cachedToken = new CachedToken(token.Value, DateTimeOffset.UtcNow + lifetime - margin);
            return token.Value;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task InvalidateAsync(string rejectedToken, CancellationToken cancellationToken)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_cachedToken?.Value == rejectedToken)
            {
                _cachedToken = null;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private sealed record CachedToken(string Value, DateTimeOffset RefreshAtUtc);
}
