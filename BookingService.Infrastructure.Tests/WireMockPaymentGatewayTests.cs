using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using BookingService.Infrastructure.Payments;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// Starts the Payment mock (Docker is required): a WireMock container loaded with the repository's
/// <c>wiremock/</c> folder, the same mappings <c>docker-compose.yml</c> mounts.
/// </summary>
public sealed class PaymentMockFixture : IAsyncLifetime
{
    private const int WireMockPort = 8080;

    // Same image and flags as docker-compose.yml.
    private readonly IContainer _container = new ContainerBuilder("wiremock/wiremock:latest")
        .WithResourceMapping(WireMockDirectory(), "/home/wiremock")
        .WithCommand("--global-response-templating", "--disable-gzip")
        .WithPortBinding(WireMockPort, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
            .ForPort(WireMockPort)
            .ForPath("/__admin/mappings")))
        .Build();

    public Uri BaseUrl { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        BaseUrl = new UriBuilder("http", _container.Hostname, _container.GetMappedPublicPort(WireMockPort)).Uri;
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    private static DirectoryInfo WireMockDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BookingService.slnx")))
            {
                return new DirectoryInfo(Path.Combine(directory.FullName, "wiremock"));
            }
        }

        throw new DirectoryNotFoundException("BookingService.slnx not found above the test output directory.");
    }
}

/// <summary>
/// The Payment client against the WireMock mock: the mappings accept what the client sends, and the failures the
/// mock simulates (selected with the scenario states below, as the e2e tests will) come back with the right status.
/// <c>/capture</c> succeeds only after the Frontend's <c>/authorize</c> approved the token (scenario
/// <c>payment-authorize</c>).
/// </summary>
public class WireMockPaymentGatewayTests : IClassFixture<PaymentMockFixture>, IAsyncLifetime
{
    // Shorter than the 15 s delay of the simulated timeouts, so the tests do not wait for it.
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(2);

    private readonly PaymentMockFixture _mock;
    private readonly HttpClient _http;

    public WireMockPaymentGatewayTests(PaymentMockFixture mock)
    {
        _mock = mock;
        _http = new HttpClient { BaseAddress = mock.BaseUrl, Timeout = Timeout.InfiniteTimeSpan };
    }

    // Every test starts with every scenario in "Started": Payment answers successfully.
    public async Task InitializeAsync() =>
        (await _http.PostAsync("__admin/scenarios/reset", null)).EnsureSuccessStatusCode();

    public Task DisposeAsync()
    {
        _http.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Init_returns_the_same_token_for_the_same_purchase()
    {
        var purchaseId = Guid.NewGuid();
        var gateway = Gateway();

        var first = await gateway.InitAsync(purchaseId, DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], 5_100_000, CancellationToken.None);
        var second = await gateway.InitAsync(purchaseId, DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Succeeded, $"pay_tok_{purchaseId}"), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Init_without_seats_does_not_match_the_contract()
    {
        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [], 5_100_000, CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Init_without_an_amount_does_not_match_the_contract()
    {
        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], 0, CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Init_when_Payment_is_unavailable()
    {
        await SetStateAsync("payment-init", "Unavailable");

        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Unavailable, null), result);
    }

    [Fact]
    public async Task Init_when_Payment_does_not_answer_in_time()
    {
        await SetStateAsync("payment-init", "Timeout");

        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.TimedOut, null), result);
    }

    [Fact]
    public async Task Capture_succeeds_and_is_idempotent_per_token()
    {
        var gateway = Gateway();
        await AuthorizeAsync("pay_tok_1", Guid.NewGuid().ToString());

        Assert.Equal(PaymentCallStatus.Succeeded, (await gateway.CaptureAsync("pay_tok_1", CancellationToken.None)).Status);
        Assert.Equal(PaymentCallStatus.Succeeded, (await gateway.CaptureAsync("pay_tok_1", CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Capture_of_a_pending_token_is_refused()
    {
        var result = await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.NotAuthorized, result.Status);
    }

    [Fact]
    public async Task Declined_then_approved_with_the_same_token_then_captured()
    {
        await SetStateAsync("payment-authorize", "Declining");
        Assert.Equal((HttpStatusCode.BadRequest, "DECLINED"), await AuthorizeAsync("pay_tok_1", Guid.NewGuid().ToString()));
        Assert.Equal(PaymentCallStatus.NotAuthorized, (await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None)).Status);

        await SetStateAsync("payment-authorize", "Started");
        Assert.Equal((HttpStatusCode.OK, "AUTHORIZED"), await AuthorizeAsync("pay_tok_1", Guid.NewGuid().ToString()));

        Assert.Equal(PaymentCallStatus.Succeeded, (await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Declines_until_the_attempt_limit_void_the_token_and_capture_is_refused()
    {
        await SetStateAsync("payment-authorize", "Declining");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.Equal((HttpStatusCode.BadRequest, "DECLINED"), await AuthorizeAsync("pay_tok_1", Guid.NewGuid().ToString()));
        }

        await SetStateAsync("payment-authorize", "LimitReached");
        Assert.Equal((HttpStatusCode.TooManyRequests, "VOID"), await AuthorizeAsync("pay_tok_1", Guid.NewGuid().ToString()));
        Assert.Equal((HttpStatusCode.TooManyRequests, "VOID"), await AuthorizeAsync("pay_tok_1", Guid.NewGuid().ToString()));

        Assert.Equal(PaymentCallStatus.NotAuthorized, (await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None)).Status);
    }

    [Theory]
    [InlineData("Started", HttpStatusCode.OK, "AUTHORIZED", "Authorized")]
    [InlineData("Declining", HttpStatusCode.BadRequest, "DECLINED", "Declining")]
    [InlineData("LimitReached", HttpStatusCode.TooManyRequests, "VOID", "Void")]
    public async Task Authorize_retried_with_the_same_key_gets_the_same_answer_without_moving_the_scenario(
        string initialState, HttpStatusCode status, string tokenStatus, string stateAfterFirstCall)
    {
        var key = Guid.NewGuid().ToString();
        await SetStateAsync("payment-authorize", initialState);

        Assert.Equal((status, tokenStatus), await AuthorizeAsync("pay_tok_1", key));
        Assert.Equal(stateAfterFirstCall, await StateAsync("payment-authorize"));

        Assert.Equal((status, tokenStatus), await AuthorizeAsync("pay_tok_1", key));
        Assert.Equal(stateAfterFirstCall, await StateAsync("payment-authorize"));
    }

    [Fact]
    public async Task Capture_of_a_token_that_is_not_authorized()
    {
        await SetStateAsync("payment-capture", "NotAuthorized");

        var result = await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.NotAuthorized, result.Status);
    }

    [Fact]
    public async Task Capture_when_Payment_is_unavailable()
    {
        await SetStateAsync("payment-capture", "Unavailable");

        var result = await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Capture_when_Payment_does_not_answer_in_time()
    {
        await SetStateAsync("payment-capture", "Timeout");

        var result = await Gateway().CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.TimedOut, result.Status);
    }

    private HttpPaymentGateway Gateway() => new(
        new HttpClient { BaseAddress = _mock.BaseUrl, Timeout = Timeout.InfiniteTimeSpan },
        new PaymentClientOptions { BaseUrl = _mock.BaseUrl.ToString(), InitTimeout = ClientTimeout },
        new PaymentOptions { CaptureTimeout = ClientTimeout },
        NullLogger<HttpPaymentGateway>.Instance);

    private async Task SetStateAsync(string scenario, string state) =>
        (await _http.PutAsJsonAsync($"__admin/scenarios/{scenario}/state", new { state })).EnsureSuccessStatusCode();

    private async Task<string> StateAsync(string scenario)
    {
        var scenarios = await _http.GetFromJsonAsync<JsonElement>("__admin/scenarios");

        return scenarios.GetProperty("scenarios").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == scenario)
            .GetProperty("state").GetString()!;
    }

    // The Frontend's call, not Booking's: Booking never calls /authorize, so the gateway has no method for it.
    private async Task<(HttpStatusCode Status, string TokenStatus)> AuthorizeAsync(string token, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "authorize")
        {
            Content = JsonContent.Create(new { cardDetails = new { number = "4111111111111111" }, token }),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await _http.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(token, body.GetProperty("token").GetString());

        return (response.StatusCode, body.GetProperty("status").GetString()!);
    }
}
