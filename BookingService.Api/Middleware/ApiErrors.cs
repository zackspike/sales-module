using System.Diagnostics;

namespace BookingService.Api.Middleware;

/// <summary>
/// Builds the common error body (<see cref="ErrorResponse"/>) for endpoint results, so every status
/// error of the API has the same shape and the same <c>statusCode</c> identifiers.
/// </summary>
internal static class ApiErrors
{
    public static IResult Create(
        int httpStatus,
        string statusCode,
        string message,
        IReadOnlyDictionary<string, string[]>? errors = null) =>
        new ErrorResult(httpStatus, statusCode, message, errors);

    public static IResult Validation(IReadOnlyDictionary<string, string[]> errors) =>
        Create(StatusCodes.Status400BadRequest, ErrorCodes.ValidationFailed, "Request validation failed.", errors);

    public static IResult SessionExpired() =>
        Create(StatusCodes.Status401Unauthorized, ErrorCodes.SessionExpired, "The purchase session expired or is missing.");

    public static IResult EventNotFound(Guid eventId) =>
        Create(StatusCodes.Status404NotFound, ErrorCodes.EventNotFound, $"Event '{eventId}' not found.");

    public static IResult SeatNotFound(Guid eventId, Guid eventSeatId) =>
        Create(StatusCodes.Status404NotFound, ErrorCodes.SeatNotFound, $"Ticket '{eventSeatId}' not found in event '{eventId}'.");

    public static IResult HeldSeatsNotFound() =>
        Create(StatusCodes.Status404NotFound, ErrorCodes.SeatNotFound, "None of the held seats exist.");

    public static IResult TicketNotFound(string ticketCode) =>
        Create(StatusCodes.Status404NotFound, ErrorCodes.TicketNotFound, $"Ticket '{ticketCode}' not found.");

    public static IResult SeatAlreadySold() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.SeatAlreadySold, "The requested seat has already been purchased.");

    public static IResult SeatHeldByAnotherPurchase() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.SeatHeldByAnotherPurchase, "The requested seat is held by another purchase.");

    public static IResult SeatLimitReached() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.SeatLimitReached, "The purchase already holds the maximum number of seats.");

    public static IResult SessionConflict() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.SessionConflict, "Another request is changing the same purchase at the same time; retry.");

    public static IResult SalesNotOpen() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.SalesNotOpen, "Sales for this event have not opened yet.");

    public static IResult SalesClosed() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.SalesClosed, "Sales for this event have closed.");

    public static IResult NoSeatsHeld() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.NoSeatsHeld, "The purchase has no held seats.");

    public static IResult PaymentNotAuthorized() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.PaymentNotAuthorized, "The purchase has no payment token or it is not authorized.");

    public static IResult IdempotencyKeyConflict() =>
        Create(StatusCodes.Status409Conflict, ErrorCodes.IdempotencyKeyConflict, "Idempotency-Key was already used for a different purchase.");

    public static IResult PaymentUnavailable() =>
        Create(StatusCodes.Status502BadGateway, ErrorCodes.PaymentUnavailable, "Payment is unavailable or returned an invalid response.");

    public static IResult PaymentTimeout() =>
        Create(StatusCodes.Status504GatewayTimeout, ErrorCodes.PaymentTimeout, "Payment did not respond in time.");

    public static IResult TooManyRequests() =>
        Create(StatusCodes.Status429TooManyRequests, ErrorCodes.TooManyRequests, "Too many requests from this address; retry after the time in Retry-After.");

    private sealed class ErrorResult(
        int httpStatus,
        string statusCode,
        string message,
        IReadOnlyDictionary<string, string[]>? errors) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = httpStatus;

            return httpContext.Response.WriteAsJsonAsync(new ErrorResponse
            {
                StatusCode = statusCode,
                Message = message,
                Errors = errors,
                TraceId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier
            });
        }
    }
}
