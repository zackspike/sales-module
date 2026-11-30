namespace BookingService.Api.Middleware;

/// <summary>
/// Values of <see cref="ErrorResponse.StatusCode"/>. Catalog of booking-service-contracts.md.
/// </summary>
public static class ErrorCodes
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string SessionExpired = "SESSION_EXPIRED";
    public const string EventNotFound = "EVENT_NOT_FOUND";
    public const string SeatNotFound = "SEAT_NOT_FOUND";
    public const string TicketNotFound = "TICKET_NOT_FOUND";
    public const string SeatAlreadySold = "SEAT_ALREADY_SOLD";
    public const string SeatHeldByAnotherPurchase = "SEAT_HELD_BY_ANOTHER_PURCHASE";
    public const string SeatLimitReached = "SEAT_LIMIT_REACHED";
    public const string NoSeatsHeld = "NO_SEATS_HELD";
    public const string PaymentNotAuthorized = "PAYMENT_NOT_AUTHORIZED";
    public const string IdempotencyKeyConflict = "IDEMPOTENCY_KEY_CONFLICT";
    public const string PaymentUnavailable = "PAYMENT_UNAVAILABLE";
    public const string PaymentTimeout = "PAYMENT_TIMEOUT";
    public const string InternalError = "INTERNAL_ERROR";

    // Outside the contract catalog: only for the generic 404 of KeyNotFoundException
    // (see GlobalExceptionMiddleware). The contract says the front treats an unknown code by its HTTP status.
    public const string ResourceNotFound = "RESOURCE_NOT_FOUND";
}
