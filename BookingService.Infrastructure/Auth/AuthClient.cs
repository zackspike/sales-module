using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.Auth;

public sealed class AuthClientOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class AuthClient
{
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);
    private readonly HttpClient _httpClient;
    private readonly AuthClientOptions _options;
    private readonly ILogger<AuthClient> _logger;

    public AuthClient(HttpClient httpClient, AuthClientOptions options, ILogger<AuthClient> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
    }

    public async Task<PartnerAccessToken> LoginAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        while (true)
        {
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.PostAsJsonAsync(
                    "auth/login",
                    new LoginRequest(_options.Username, _options.Password),
                    cancellationToken);
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                var delay = RetryDelay(failures++, null);
                _logger.LogWarning(exception, "Auth timed out; retrying partner login in {RetryDelay}.", delay);
                await Task.Delay(delay, cancellationToken);
                continue;
            }
            catch (HttpRequestException exception) when (exception.StatusCode is null)
            {
                var delay = RetryDelay(failures++, null);
                _logger.LogWarning(exception, "Auth could not be reached; retrying partner login in {RetryDelay}.", delay);
                await Task.Delay(delay, cancellationToken);
                continue;
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    var login = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken: cancellationToken)
                        ?? throw new JsonException("Auth returned an empty partner-login response.");
                    if (string.IsNullOrWhiteSpace(login.AccessToken)
                        || !string.Equals(login.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                        || login.ExpiresIn is not > 0)
                    {
                        throw new JsonException("Auth returned an invalid partner-login response.");
                    }

                    return new PartnerAccessToken(login.AccessToken, login.ExpiresIn.Value);
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    _logger.LogCritical("Auth rejected the configured partner credentials; check Auth:Username and Auth:Password.");
                    throw new HttpRequestException("Auth rejected the configured partner credentials.", null, response.StatusCode);
                }

                if (response.StatusCode is HttpStatusCode.TooManyRequests
                    or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout)
                {
                    var retryAfter = RetryAfterOf(response);
                    var delay = RetryDelay(failures++, retryAfter);
                    _logger.LogWarning(
                        "Auth answered {StatusCode}; retrying partner login in {RetryDelay}.",
                        (int)response.StatusCode,
                        delay);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                throw new HttpRequestException(
                    $"Auth answered {(int)response.StatusCode} to the partner login.",
                    null,
                    response.StatusCode);
            }
        }
    }

    private static TimeSpan RetryDelay(int failures, TimeSpan? retryAfter)
    {
        var ceiling = Math.Min(Math.Pow(2, Math.Min(failures, 8)), MaxRetryDelay.TotalSeconds);
        var delay = TimeSpan.FromSeconds(ceiling / 2 + Random.Shared.NextDouble() * ceiling / 2);
        if (retryAfter is { } wait && wait > delay)
        {
            delay = wait;
        }

        return delay > TimeSpan.FromMilliseconds(int.MaxValue)
            ? TimeSpan.FromMilliseconds(int.MaxValue)
            : delay;
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => (TimeSpan?)null
        };

        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private sealed record LoginRequest(string Username, string Password);
    private sealed record LoginResponse(string? AccessToken, string? TokenType, int? ExpiresIn);
}

public sealed record PartnerAccessToken(string Value, int ExpiresInSeconds);
