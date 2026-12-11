using System.Diagnostics;
using BookingService.Api.Contracts;
using BookingService.Api.Middleware;
using BookingService.Api.RateLimiting;
using BookingService.Application.Purchases.Commands;
using BookingService.Application.Purchases.Queries;
using Microsoft.AspNetCore.Mvc;

namespace BookingService.Api.Endpoints;

/// <summary>
/// HTTP surface of the purchase session: start it, read it, start the payment and pay. Each endpoint only
/// binds input, calls its handler and maps the outcome to a status code. The purchase comes from the
/// purchase cookie, never from the route or the body.
/// </summary>
public static class PurchaseEndpoints
{
    public static IEndpointRouteBuilder MapPurchaseEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/purchase", StartPurchase)
            .WithTags("Purchase")
            .WithName("StartPurchase")
            .WithSummary("Start a purchase")
            .WithDescription("Creates the purchase session for an event and sets the purchase cookie (HttpOnly), which carries the purchaseId and expires with the session. Held seats expire at the same time. Limited per client IP: over the limit it answers 429 with a Retry-After header.")
            .RequireRateLimiting(PurchaseRateLimit.PolicyName)
            .Produces<StartedPurchaseResponse>(StatusCodes.Status201Created)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status429TooManyRequests)
            .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError);

        app.MapGet("/purchase", GetPurchase)
            .WithTags("Purchase")
            .WithName("GetPurchase")
            .WithSummary("Get the purchase")
            .WithDescription("Returns the caller's purchase (from the purchase cookie): its event, when it expires and the seats it holds, so the front can resume it after a reload. It carries no payment token, name or email; call POST /startpayment again for the token.")
            .Produces<PurchaseResponse>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError);

        app.MapPost("/startpayment", StartPayment)
            .WithTags("Purchase")
            .WithName("StartPayment")
            .WithSummary("Start the payment")
            .WithDescription("Asks Payment for a payment token for the seats the purchase holds. Calling it again after the held seats changed cancels the previous token and issues a new one with the same deadline.")
            .Produces<StartedPaymentResponse>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError)
            .Produces<ErrorResponse>(StatusCodes.Status502BadGateway)
            .Produces<ErrorResponse>(StatusCodes.Status504GatewayTimeout);

        app.MapPost("/purchase/pay", ConfirmPurchase)
            .WithTags("Purchase")
            .WithName("ConfirmPurchase")
            .WithSummary("Pay")
            .WithDescription("Sells the held seats, records ticketSold and captures the payment in one transaction. Requires an Idempotency-Key header (UUID): the same key again returns the same tickets (200 OK).")
            .Produces<ConfirmedPurchaseResponse>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError)
            .Produces<ErrorResponse>(StatusCodes.Status502BadGateway)
            .Produces<ErrorResponse>(StatusCodes.Status504GatewayTimeout);

        return app;
    }

    /// <summary>
    /// Starts the purchase session and issues the purchase cookie.
    /// </summary>
    /// <param name="request">Event, name and email of the buyer.</param>
    /// <param name="httpContext">Sets the purchase cookie on success.</param>
    /// <param name="handler">Application command handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="201">Session created; the purchase cookie is set.</response>
    /// <response code="400">VALIDATION_FAILED: eventId empty; name empty or too long; email empty, invalid or too long.</response>
    /// <response code="404">EVENT_NOT_FOUND: the event does not exist.</response>
    /// <response code="409">SALES_NOT_OPEN or SALES_CLOSED: now is outside the event's sales window.</response>
    /// <response code="429">TOO_MANY_REQUESTS: this client IP started too many purchases; retry after Retry-After seconds.</response>
    /// <response code="500">Unhandled server error captured by global exception middleware.</response>
    private static async Task<IResult> StartPurchase(
        StartPurchaseRequest request,
        HttpContext httpContext,
        [FromServices] StartPurchaseHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new StartPurchaseCommand(request.EventId, request.Name, request.Email),
            cancellationToken);

        if (result.Status == StartPurchaseStatus.Started)
        {
            PurchaseCookie.Write(httpContext.Response, result.Purchase!.PurchaseId, result.Purchase.ExpiresAtUtc);
        }

        return result.Status switch
        {
            StartPurchaseStatus.Started => Results.Json(
                StartedPurchaseResponse.From(result.Purchase!),
                statusCode: StatusCodes.Status201Created),
            StartPurchaseStatus.Invalid => ApiErrors.Validation(result.Errors),
            StartPurchaseStatus.EventNotFound => ApiErrors.EventNotFound(request.EventId),
            StartPurchaseStatus.SalesNotOpen => ApiErrors.SalesNotOpen(),
            StartPurchaseStatus.SalesClosed => ApiErrors.SalesClosed(),
            _ => throw new UnreachableException($"Unhandled start purchase status '{result.Status}'.")
        };
    }

    /// <summary>
    /// Returns the caller's live purchase, to resume it after a reload.
    /// </summary>
    /// <param name="httpRequest">Carries the purchase cookie.</param>
    /// <param name="handler">Application query handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">The purchase, its deadline and the event seat ids it holds.</response>
    /// <response code="401">SESSION_EXPIRED: no cookie, an invalid cookie or the session expired.</response>
    /// <response code="500">Unhandled server error captured by global exception middleware.</response>
    private static async Task<IResult> GetPurchase(
        HttpRequest httpRequest,
        [FromServices] GetPurchaseHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new GetPurchaseQuery(PurchaseCookie.ReadPurchaseId(httpRequest)),
            cancellationToken);

        return result.Status switch
        {
            GetPurchaseStatus.Found => Results.Ok(PurchaseResponse.From(result.Purchase!)),
            GetPurchaseStatus.SessionExpired => ApiErrors.SessionExpired(),
            _ => throw new UnreachableException($"Unhandled get purchase status '{result.Status}'.")
        };
    }

    /// <summary>
    /// Asks Payment for the payment token of the purchase.
    /// </summary>
    /// <param name="httpRequest">Carries the purchase cookie.</param>
    /// <param name="handler">Application command handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">Token available (the same one if it is still valid and the seats did not change).</response>
    /// <response code="401">SESSION_EXPIRED: no cookie or the session expired.</response>
    /// <response code="409">NO_SEATS_HELD: the purchase holds no seats.</response>
    /// <response code="500">Unhandled server error captured by global exception middleware.</response>
    /// <response code="502">PAYMENT_UNAVAILABLE: Payment is down or answered something invalid.</response>
    /// <response code="504">PAYMENT_TIMEOUT: Payment did not answer in time.</response>
    private static async Task<IResult> StartPayment(
        HttpRequest httpRequest,
        [FromServices] StartPaymentHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new StartPaymentCommand(PurchaseCookie.ReadPurchaseId(httpRequest)),
            cancellationToken);

        return result.Status switch
        {
            StartPaymentStatus.Started => Results.Ok(StartedPaymentResponse.From(result.Payment!)),
            StartPaymentStatus.SessionExpired => ApiErrors.SessionExpired(),
            StartPaymentStatus.NoSeatsHeld => ApiErrors.NoSeatsHeld(),
            StartPaymentStatus.PaymentUnavailable => ApiErrors.PaymentUnavailable(),
            StartPaymentStatus.PaymentTimeout => ApiErrors.PaymentTimeout(),
            _ => throw new UnreachableException($"Unhandled start payment status '{result.Status}'.")
        };
    }

    /// <summary>
    /// Pays: sells the held seats and captures the payment, with idempotency protection.
    /// </summary>
    /// <param name="idempotencyKey">Idempotency-Key header (UUID). Missing or not a UUID is rejected with 400.</param>
    /// <param name="httpRequest">Carries the purchase cookie.</param>
    /// <param name="handler">Application command handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">Payment captured and tickets issued (also on a replay with the same key).</response>
    /// <response code="400">VALIDATION_FAILED: the Idempotency-Key is missing or not a UUID.</response>
    /// <response code="401">SESSION_EXPIRED: no cookie, the session expired or too little time is left; Payment is not called.</response>
    /// <response code="404">SEAT_NOT_FOUND: none of the held seats exists.</response>
    /// <response code="409">NO_SEATS_HELD, PAYMENT_NOT_AUTHORIZED, SEAT_ALREADY_SOLD or IDEMPOTENCY_KEY_CONFLICT.</response>
    /// <response code="500">Unhandled server error captured by global exception middleware.</response>
    /// <response code="502">PAYMENT_UNAVAILABLE: Payment is down or rejected the capture; nothing is sold.</response>
    /// <response code="504">PAYMENT_TIMEOUT: Payment did not answer in time; nothing is sold.</response>
    private static async Task<IResult> ConfirmPurchase(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        HttpRequest httpRequest,
        [FromServices] ConfirmPurchaseHandler handler,
        CancellationToken cancellationToken)
    {
        // A header that is missing or not a UUID becomes Guid.Empty: the handler answers Invalid (400).
        var key = Guid.TryParse(idempotencyKey, out var parsedKey) ? parsedKey : Guid.Empty;

        var result = await handler.HandleAsync(
            new ConfirmPurchaseCommand(PurchaseCookie.ReadPurchaseId(httpRequest), key),
            cancellationToken);

        return result.Status switch
        {
            ConfirmPurchaseStatus.Purchased or ConfirmPurchaseStatus.Replayed =>
                Results.Ok(ConfirmedPurchaseResponse.From(result.Purchase!)),
            ConfirmPurchaseStatus.Invalid => ApiErrors.Validation(result.Errors),
            ConfirmPurchaseStatus.SessionExpired => ApiErrors.SessionExpired(),
            ConfirmPurchaseStatus.NoSeatsHeld => ApiErrors.NoSeatsHeld(),
            ConfirmPurchaseStatus.PaymentNotAuthorized => ApiErrors.PaymentNotAuthorized(),
            ConfirmPurchaseStatus.AlreadySold => ApiErrors.SeatAlreadySold(),
            ConfirmPurchaseStatus.EventSeatNotFound => ApiErrors.HeldSeatsNotFound(),
            ConfirmPurchaseStatus.IdempotencyKeyConflict => ApiErrors.IdempotencyKeyConflict(),
            ConfirmPurchaseStatus.PaymentUnavailable => ApiErrors.PaymentUnavailable(),
            ConfirmPurchaseStatus.PaymentTimeout => ApiErrors.PaymentTimeout(),
            _ => throw new UnreachableException($"Unhandled confirm purchase status '{result.Status}'.")
        };
    }
}
