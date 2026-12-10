using System.Net;
using System.Text;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using BookingService.Infrastructure.Payments;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

/// <summary>
/// How <see cref="HttpPaymentGateway"/> talks to Payment and translates every answer and failure, against a fake
/// HTTP handler. <see cref="WireMockPaymentGatewayTests"/> runs the same client against the WireMock mock.
/// </summary>
public class HttpPaymentGatewayTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(200);

    private readonly Guid _purchaseId = Guid.Parse("3f0b6a1e-8c1d-4c55-9b39-0d6c1b0f8a21");
    private readonly Guid _eventSeatId = Guid.Parse("9b1c2d3e-4f50-4a6b-8c7d-8e9f0a1b2c3d");
    private readonly DateTime _expiresAtUtc = new(2026, 11, 16, 8, 10, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Init_posts_the_contract_body_and_returns_the_token()
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.OK, """{ "token": "pay_tok_1" }"""));

        var result = await Gateway(payment).InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Succeeded, "pay_tok_1"), result);
        var request = Assert.Single(payment.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://payment.test/api/init", request.Uri);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(_purchaseId.ToString(), body.RootElement.GetProperty("purchaseId").GetString());
        Assert.Equal("2026-11-16T08:10:00Z", body.RootElement.GetProperty("expiresAt").GetString());
        Assert.Equal(_eventSeatId.ToString(), body.RootElement.GetProperty("eventSeatIds")[0].GetString());
        Assert.Equal(510_000, body.RootElement.GetProperty("amount").GetInt64()); // $5,100.00 in cents
        Assert.Equal("USD", body.RootElement.GetProperty("currency").GetString());
    }

    [Theory]
    [InlineData(65_500, 6_550)] // $65.50
    [InlineData(65_505, 6_551)] // half a cent rounds away from zero
    [InlineData(65_504, 6_550)]
    public async Task Init_sends_the_amount_in_whole_cents(long thousandths, long cents)
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.OK, """{ "token": "pay_tok_1" }"""));

        await Gateway(payment).InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], thousandths, CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(payment.Requests).Body);
        Assert.Equal(cents, body.RootElement.GetProperty("amount").GetInt64());
    }

    [Fact]
    public async Task Init_writes_an_unspecified_kind_expiry_as_utc()
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.OK, """{ "token": "pay_tok_1" }"""));
        var unspecified = DateTime.SpecifyKind(_expiresAtUtc, DateTimeKind.Unspecified);

        await Gateway(payment).InitAsync(_purchaseId, unspecified, [_eventSeatId], 5_100_000, CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(payment.Requests).Body);
        Assert.Equal("2026-11-16T08:10:00Z", body.RootElement.GetProperty("expiresAt").GetString());
    }

    [Fact]
    public async Task Init_accepts_201_created()
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.Created, """{ "token": "pay_tok_1" }"""));

        var result = await Gateway(payment).InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Succeeded, result.Status);
    }

    [Theory]
    [InlineData("""{ "token": "" }""")]
    [InlineData("""{ }""")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("""[ "pay_tok_1" ]""")]
    public async Task Init_with_an_invalid_body_is_unavailable(string body)
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.OK, body));

        var result = await Gateway(payment).InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Unavailable, null), result);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Init_with_an_error_status_is_unavailable_and_not_retried(HttpStatusCode status)
    {
        var payment = new FakePayment(_ => Json(status, """{ "token": "pay_tok_1" }"""));

        var result = await Gateway(payment).InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Unavailable, null), result);
        Assert.Single(payment.Requests);
    }

    [Fact]
    public async Task Init_when_Payment_is_down_is_unavailable()
    {
        var payment = new FakePayment(HttpResponseMessage (_) => throw new HttpRequestException("Connection refused"));

        var result = await Gateway(payment).InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.Unavailable, null), result);
    }

    [Fact]
    public async Task Init_without_an_answer_in_time_times_out()
    {
        var payment = FakePayment.NeverAnswers();

        var result = await Gateway(payment, initTimeout: ShortTimeout)
            .InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, CancellationToken.None);

        Assert.Equal(new PaymentInitResult(PaymentCallStatus.TimedOut, null), result);
    }

    [Fact]
    public async Task Init_cancelled_by_the_caller_propagates_the_cancellation()
    {
        var payment = FakePayment.NeverAnswers();
        using var caller = new CancellationTokenSource(ShortTimeout);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Gateway(payment, initTimeout: TimeSpan.FromMinutes(1))
            .InitAsync(_purchaseId, _expiresAtUtc, [_eventSeatId], 5_100_000, caller.Token));
    }

    [Fact]
    public async Task Capture_patches_the_token_and_succeeds_on_200()
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.OK, """{ "status": "CAPTURED" }"""));

        var result = await Gateway(payment).CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Succeeded, result.Status);
        var request = Assert.Single(payment.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("http://payment.test/api/capture", request.Uri);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("pay_tok_1", body.RootElement.GetProperty("token").GetString());
    }

    [Fact]
    public async Task Capture_of_a_token_that_is_not_authorized_is_not_retried()
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.Conflict, "{}"));

        var result = await Gateway(payment, captureAttempts: 2).CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.NotAuthorized, result.Status);
        Assert.Single(payment.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task Capture_rejected_by_Payment_is_unavailable_and_not_retried(HttpStatusCode status)
    {
        var payment = new FakePayment(_ => Json(status, "{}"));

        var result = await Gateway(payment, captureAttempts: 2).CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
        Assert.Single(payment.Requests);
    }

    [Fact]
    public async Task Capture_with_one_attempt_is_not_retried()
    {
        var payment = new FakePayment(_ => Json(HttpStatusCode.ServiceUnavailable, "{}"));

        var result = await Gateway(payment, captureAttempts: 1).CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
        Assert.Single(payment.Requests);
    }

    [Fact]
    public async Task Capture_without_an_answer_in_time_times_out_even_when_the_caller_does_not_cancel()
    {
        var payment = FakePayment.NeverAnswers();

        var result = await Gateway(payment, captureTimeout: ShortTimeout).CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.TimedOut, result.Status);
        Assert.Single(payment.Requests);
    }

    [Fact]
    public async Task Capture_retries_a_timeout_with_the_same_token_when_two_attempts_are_configured()
    {
        var calls = 0;
        var payment = new FakePayment(async cancellationToken =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Json(HttpStatusCode.OK, """{ "status": "CAPTURED" }""");
        });

        var result = await Gateway(payment, captureTimeout: ShortTimeout, captureAttempts: 2)
            .CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Succeeded, result.Status);
        Assert.Equal(2, payment.Requests.Count);
        Assert.All(payment.Requests, request => Assert.Contains("pay_tok_1", request.Body));
    }

    [Fact]
    public async Task Capture_retries_a_transient_failure_and_reports_the_last_one()
    {
        var calls = 0;
        var payment = new FakePayment(_ => Interlocked.Increment(ref calls) == 1
            ? throw new HttpRequestException("Connection reset")
            : Json(HttpStatusCode.BadGateway, "{}"));

        var result = await Gateway(payment, captureAttempts: 2).CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Unavailable, result.Status);
        Assert.Equal(2, payment.Requests.Count);
    }

    [Fact]
    public async Task Capture_stops_after_the_configured_attempts()
    {
        var payment = FakePayment.NeverAnswers();

        var result = await Gateway(payment, captureTimeout: ShortTimeout, captureAttempts: 2)
            .CaptureAsync("pay_tok_1", CancellationToken.None);

        Assert.Equal(PaymentCallStatus.TimedOut, result.Status);
        Assert.Equal(2, payment.Requests.Count);
    }

    private static HttpPaymentGateway Gateway(
        FakePayment payment,
        TimeSpan? initTimeout = null,
        TimeSpan? captureTimeout = null,
        int captureAttempts = 1)
    {
        var http = new HttpClient(payment)
        {
            BaseAddress = new Uri("http://payment.test/api/"),
            Timeout = Timeout.InfiniteTimeSpan
        };

        return new HttpPaymentGateway(
            http,
            new PaymentClientOptions { BaseUrl = "http://payment.test/api/", InitTimeout = initTimeout ?? TimeSpan.FromSeconds(5) },
            new PaymentOptions { CaptureTimeout = captureTimeout ?? TimeSpan.FromSeconds(10), CaptureAttempts = captureAttempts },
            NullLogger<HttpPaymentGateway>.Instance);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed record RecordedRequest(HttpMethod Method, string Uri, string Body);

    /// <summary>Records every request and answers with <c>respond</c>.</summary>
    private sealed class FakePayment : HttpMessageHandler
    {
        private readonly Func<CancellationToken, Task<HttpResponseMessage>> _respond;
        private readonly List<RecordedRequest> _requests = [];

        public FakePayment(Func<CancellationToken, HttpResponseMessage> respond)
            : this(cancellationToken => Task.FromResult(respond(cancellationToken)))
        {
        }

        public FakePayment(Func<CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public IReadOnlyList<RecordedRequest> Requests
        {
            get
            {
                lock (_requests)
                {
                    return _requests.ToList();
                }
            }
        }

        /// <summary>Payment that accepts the request but never answers, until the call is cancelled.</summary>
        public static FakePayment NeverAnswers() => new(async cancellationToken =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        });

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_requests)
            {
                _requests.Add(new RecordedRequest(request.Method, request.RequestUri!.ToString(), body));
            }

            return await _respond(cancellationToken);
        }
    }
}
