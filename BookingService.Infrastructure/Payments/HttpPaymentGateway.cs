using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.Payments;

/// <summary>
/// Payment's <c>POST /init</c> and <c>PATCH /capture</c> over HTTP (section 2 of the contract). Every failure
/// becomes a <see cref="PaymentCallStatus"/> instead of an exception: Payment down, an unexpected status or an
/// invalid body is <see cref="PaymentCallStatus.Unavailable"/> (502), and no answer within the timeout is
/// <see cref="PaymentCallStatus.TimedOut"/> (504). Only a cancellation of the caller's own token propagates.
/// <para>
/// Each call enforces its own timeout (<c>Payment:InitTimeout</c>, <c>Payment:CaptureTimeout</c>), independent of
/// the caller's token: "Pagar" captures with <see cref="CancellationToken.None"/> inside an open transaction
/// (decision 23), so this timeout is what bounds how long the transaction waits for Payment.
/// </para>
/// </summary>
public sealed class HttpPaymentGateway : IPaymentGateway
{
    /// <summary>Name of the <see cref="HttpClient"/> registered for Payment.</summary>
    public const string HttpClientName = "Payment";

    // Relative, so the path prefix of Payment:BaseUrl is kept.
    private const string InitPath = "init";
    private const string CapturePath = "capture";

    // ISO 4217. Prices come from EventService in US dollars (its ADR-005), and so are charged.
    private const string Currency = "USD";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly PaymentClientOptions _clientOptions;
    private readonly PaymentOptions _paymentOptions;
    private readonly ILogger<HttpPaymentGateway> _logger;

    public HttpPaymentGateway(
        HttpClient http,
        PaymentClientOptions clientOptions,
        PaymentOptions paymentOptions,
        ILogger<HttpPaymentGateway> logger)
    {
        _http = http;
        _clientOptions = clientOptions;
        _paymentOptions = paymentOptions;
        _logger = logger;
    }

    /// <summary>
    /// Asks Payment for the token once, with no retry: <c>/init</c> is idempotent per purchase, so the front can
    /// simply call <c>POST /startpayment</c> again, and a retry here would double the wait of that request.
    /// </summary>
    public async Task<PaymentInitResult> InitAsync(
        Guid purchaseId,
        DateTime expiresAtUtc,
        IReadOnlyList<Guid> eventSeatIds,
        long amount,
        CancellationToken cancellationToken)
    {
        var request = new InitRequest(purchaseId, AsUtc(expiresAtUtc), eventSeatIds, ToCents(amount), Currency);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_clientOptions.InitTimeout);

        try
        {
            using var response = await _http.PostAsJsonAsync(InitPath, request, Json, timeout.Token);
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            {
                _logger.LogWarning(
                    "Payment /init for purchase {PurchaseId} answered {StatusCode}.",
                    purchaseId,
                    (int)response.StatusCode);
                return new PaymentInitResult(PaymentCallStatus.Unavailable, null);
            }

            var body = await response.Content.ReadFromJsonAsync<InitResponse>(Json, timeout.Token);
            if (string.IsNullOrWhiteSpace(body?.Token))
            {
                _logger.LogWarning("Payment /init for purchase {PurchaseId} answered without a token.", purchaseId);
                return new PaymentInitResult(PaymentCallStatus.Unavailable, null);
            }

            return new PaymentInitResult(PaymentCallStatus.Succeeded, body.Token);
        }
        catch (Exception exception) when (FailureOf(exception, cancellationToken) is { } status)
        {
            _logger.LogWarning(exception, "Payment /init for purchase {PurchaseId} failed: {Status}.", purchaseId, status);
            return new PaymentInitResult(status, null);
        }
    }

    /// <summary>
    /// Captures with up to <see cref="PaymentOptions.CaptureAttempts"/> attempts of
    /// <see cref="PaymentOptions.CaptureTimeout"/> each, the same budget the payment margin reserves. Only an
    /// uncertain or transient failure (timeout, transport error, 5xx) is retried, with the same token, which
    /// <c>/capture</c> must treat idempotently (decision 11). A 200 is <see cref="PaymentCallStatus.Succeeded"/>
    /// whether Payment captured now or already had; a 409 means the token is not <c>AUTHORIZED</c>.
    /// </summary>
    public async Task<PaymentCaptureResult> CaptureAsync(string token, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var attempts = _paymentOptions.CaptureAttempts;
        for (var attempt = 1; ; attempt++)
        {
            var (status, retryable) = await CaptureOnceAsync(token, attempt, attempts, cancellationToken);
            if (!retryable || attempt >= attempts)
            {
                return new PaymentCaptureResult(status);
            }
        }
    }

    private async Task<(PaymentCallStatus Status, bool Retryable)> CaptureOnceAsync(
        string token,
        int attempt,
        int attempts,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_paymentOptions.CaptureTimeout);

        try
        {
            using var response = await _http.PatchAsJsonAsync(CapturePath, new CaptureRequest(token), Json, timeout.Token);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return (PaymentCallStatus.Succeeded, false);
                case HttpStatusCode.Conflict:
                    _logger.LogWarning("Payment /capture refused a token that is not authorized.");
                    return (PaymentCallStatus.NotAuthorized, false);
                default:
                    _logger.LogWarning(
                        "Payment /capture attempt {Attempt}/{Attempts} answered {StatusCode}.",
                        attempt,
                        attempts,
                        (int)response.StatusCode);
                    // A 5xx may be transient; any other answer is a rejection a retry would not change.
                    return (PaymentCallStatus.Unavailable, (int)response.StatusCode >= 500);
            }
        }
        catch (Exception exception) when (FailureOf(exception, cancellationToken) is { } status)
        {
            _logger.LogWarning(
                exception,
                "Payment /capture attempt {Attempt}/{Attempts} failed: {Status}.",
                attempt,
                attempts,
                status);
            return (status, true);
        }
    }

    /// <summary>
    /// How a failed call is reported, or null to let the exception propagate: a cancellation that is not ours
    /// (the caller's token) or anything that is not a transport or format problem.
    /// </summary>
    private static PaymentCallStatus? FailureOf(Exception exception, CancellationToken callerToken) => exception switch
    {
        OperationCanceledException when !callerToken.IsCancellationRequested => PaymentCallStatus.TimedOut,
        HttpRequestException or JsonException or NotSupportedException => PaymentCallStatus.Unavailable,
        _ => null
    };

    /// <summary>
    /// The contract's dates are ISO-8601 UTC (<c>...Z</c>); a <see cref="DateTime"/> of unspecified kind would be
    /// written without the zone.
    /// </summary>
    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>
    /// Payment takes an integer of cents ($1,500.00 is <c>150000</c>); Booking's prices are thousandths of a dollar.
    /// A total with a fraction of a cent (EventService allows prices like <c>65505</c>) is rounded to the nearest
    /// cent, half away from zero.
    /// </summary>
    private static long ToCents(long thousandths) =>
        (long)Math.Round(thousandths / 10m, MidpointRounding.AwayFromZero);

    private sealed record InitRequest(
        Guid PurchaseId,
        DateTime ExpiresAt,
        IReadOnlyList<Guid> EventSeatIds,
        long Amount,
        string Currency);

    private sealed record InitResponse(string? Token);

    private sealed record CaptureRequest(string Token);
}
