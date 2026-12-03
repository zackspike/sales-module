using System.Net.Http.Json;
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

        var first = await gateway.InitAsync(purchaseId, DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], CancellationToken.None);
        var second = await gateway.InitAsync(purchaseId, DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Succeeded, $"pay_tok_{purchaseId}"), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Init_without_seats_does_not_match_the_contract()
    {
        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [], CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Init_when_Payment_is_unavailable()
    {
        await SetStateAsync("payment-init", "Unavailable");

        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Unavailable, null), result);
    }

    [Fact]
    public async Task Init_when_Payment_does_not_answer_in_time()
    {
        await SetStateAsync("payment-init", "Timeout");

        var result = await Gateway().InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.TimedOut, null), result);
    }

    [Fact]
    public async Task Capture_succeeds_and_is_idempotent_per_token()
    {
        var gateway = Gateway();

        Assert.Equal(PaymentCallStatus.Succeeded, (await gateway.CaptureAsync("pay_tok_1", CancellationToken.None)).Status);
        Assert.Equal(PaymentCallStatus.Succeeded, (await gateway.CaptureAsync("pay_tok_1", CancellationToken.None)).Status);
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
}
