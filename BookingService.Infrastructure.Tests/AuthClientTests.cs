using System.Net;
using System.Text;
using BookingService.Infrastructure.Auth;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public class AuthClientTests
{
    [Fact]
    public async Task Login_401_is_not_retried()
    {
        var handler = new QueueHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var client = Client(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.LoginAsync(CancellationToken.None));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task Login_retries_503_after_the_retry_after_deadline()
    {
        var retryAt = DateTimeOffset.UtcNow.AddMilliseconds(700);
        var handler = new QueueHandler(call =>
        {
            if (call == 1)
            {
                var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                unavailable.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAt);
                return Task.FromResult(unavailable);
            }

            return Task.FromResult(TokenResponse("token-a"));
        });
        var client = Client(handler);
        var started = DateTimeOffset.UtcNow;

        var token = await client.LoginAsync(CancellationToken.None);

        Assert.Equal("token-a", token.Value);
        Assert.Equal(2, handler.CallCount);
        Assert.True(DateTimeOffset.UtcNow >= retryAt);
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromMilliseconds(600));
    }

    [Fact]
    public async Task Concurrent_requests_share_one_cached_login()
    {
        var handler = new QueueHandler(_ => Task.FromResult(TokenResponse("token-a")));
        var provider = new PartnerTokenProvider(Client(handler));

        var tokens = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => provider.GetTokenAsync(CancellationToken.None)));

        Assert.All(tokens, token => Assert.Equal("token-a", token));
        Assert.Equal(1, handler.CallCount);
    }

    private static AuthClient Client(QueueHandler handler) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("http://auth.test/") },
            new AuthClientOptions(),
            NullLogger<AuthClient>.Instance);

    private static HttpResponseMessage TokenResponse(string token) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $$"""{"accessToken":"{{token}}","tokenType":"Bearer","expiresIn":28800}""",
            Encoding.UTF8,
            "application/json")
    };

    private sealed class QueueHandler(Func<int, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return respond(CallCount);
        }
    }
}
