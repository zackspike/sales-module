namespace BookingService.Infrastructure.EventService;

/// <summary>
/// EventService did not answer in time, could not be reached, or answered <c>429</c>, <c>502</c>, <c>503</c> or <c>504</c>: the
/// failures its contract allows a client to retry, with backoff and no sooner than <see cref="RetryAfter"/>.
/// Any other error answer is an <see cref="HttpRequestException"/> with its status code, and is not retried.
/// </summary>
public sealed class EventServiceUnavailableException : Exception
{
    public EventServiceUnavailableException(string message, TimeSpan? retryAfter, Exception? innerException = null)
        : base(message, innerException)
    {
        RetryAfter = retryAfter;
    }

    /// <summary>EventService's <c>Retry-After</c>, when it sent one.</summary>
    public TimeSpan? RetryAfter { get; }
}
