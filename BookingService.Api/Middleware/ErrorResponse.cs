using System.Text.Json.Serialization;

namespace BookingService.Api.Middleware;

/// <summary>
/// Common JSON error body of the API (booking-service-contracts.md, "Formato de error").
/// </summary>
public sealed class ErrorResponse
{
    /// <summary>
    /// Stable error identifier the front end evaluates (e.g. 'SEAT_ALREADY_SOLD'). The HTTP status
    /// alone is not enough: one status can have several causes. See <see cref="ErrorCodes"/>.
    /// </summary>
    public string StatusCode { get; init; } = string.Empty;

    /// <summary>
    /// Technical description in English, for logs and debugging. Not meant for end users.
    /// </summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// Errors by field. Only present for VALIDATION_FAILED.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }

    /// <summary>
    /// Identifier to trace the request in the Booking logs.
    /// </summary>
    public string TraceId { get; init; } = string.Empty;

    /// <summary>
    /// Exception details. Only present in Development.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Details { get; init; }
}
