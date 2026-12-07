using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace BookingService.Infrastructure.VenueService;

/// <summary>
/// Adds Auth's bearer token to VenueService's requests; on a 401 the token is dropped and the request is sent once
/// more with a new one.
/// </summary>
public sealed class AuthTokenHandler : DelegatingHandler
{
    private readonly AuthTokenProvider _tokens;

    public AuthTokenHandler(AuthTokenProvider tokens)
    {
        _tokens = tokens;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await _tokens.GetAsync(refused: null, cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        // Only GETs go through here, so the request can be sent again as it is.
        response.Dispose();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetAsync(token, cancellationToken));
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Logs in to Auth (<c>POST auth/login</c>) with the partner account of <see cref="AuthOptions"/> and reuses the token
/// until shortly before its <c>expiresIn</c>. One per process, so every request shares the token.
/// </summary>
public sealed class AuthTokenProvider : IDisposable
{
    public const string HttpClientName = "auth";

    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AuthOptions _options;
    private readonly SemaphoreSlim _login = new(1, 1);
    private string? _token;
    private DateTime _expiresAtUtc;

    public AuthTokenProvider(IHttpClientFactory httpClientFactory, AuthOptions options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
    }

    /// <param name="refused">A token VenueService refused: a new one is requested unless another request already did.</param>
    /// <exception cref="HttpRequestException">Auth could not be reached or refused the login.</exception>
    public async Task<string> GetAsync(string? refused, CancellationToken cancellationToken)
    {
        await _login.WaitAsync(cancellationToken);
        try
        {
            if (_token is not null && _token != refused && DateTime.UtcNow < _expiresAtUtc)
            {
                return _token;
            }

            using var response = await _httpClientFactory.CreateClient(HttpClientName).PostAsJsonAsync(
                "auth/login",
                new { username = _options.Username, password = _options.Password },
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // The body is not logged: it may echo the username.
                throw new HttpRequestException(
                    $"Auth answered {(int)response.StatusCode} to Booking's login.", null, response.StatusCode);
            }

            var login = await response.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken);
            if (string.IsNullOrEmpty(login?.AccessToken))
            {
                throw new HttpRequestException("Auth's login answer has no access token.");
            }

            _token = login.AccessToken;
            _expiresAtUtc = DateTime.UtcNow + TimeSpan.FromSeconds(login.ExpiresIn) - ExpiryMargin;
            return _token;
        }
        finally
        {
            _login.Release();
        }
    }

    public void Dispose() => _login.Dispose();

    private sealed record LoginResponse(string? AccessToken, int ExpiresIn);
}
