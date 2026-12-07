namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// A message waiting in the transactional outbox, or already published by <see cref="OutboxRelay"/>.
/// <see cref="Payload"/> is the <c>data</c> of the envelope (contract, section 3) as JSON.
/// </summary>
public sealed class OutboxMessage
{
    /// <summary>The <c>messageId</c> consumers use to deduplicate (delivery is at least once).</summary>
    public Guid Id { get; init; }

    public string Type { get; init; } = string.Empty;

    public DateTime OccurredAtUtc { get; init; }

    public string Payload { get; init; } = string.Empty;

    /// <summary>
    /// The broker key that keeps related messages in order (they go to the same partition); null when the order
    /// of this message does not matter. <c>ticketSold</c> uses the event id.
    /// </summary>
    public string? PartitionKey { get; init; }

    /// <summary>
    /// W3C <c>traceparent</c> of the activity that wrote this message (the purchase), so the relay's producer span
    /// continues that trace. Null when the message was written outside a trace, or before this column existed:
    /// it is still published, starting a new trace.
    /// </summary>
    public string? TraceParent { get; init; }

    /// <summary>W3C <c>tracestate</c> that travels with <see cref="TraceParent"/>; null when absent.</summary>
    public string? TraceState { get; init; }

    /// <summary>When the broker confirmed the message; null while it is pending.</summary>
    public DateTime? PublishedAtUtc { get; set; }

    /// <summary>Failed publication attempts so far.</summary>
    public int Attempts { get; set; }

    /// <summary>Why the last attempt failed, for diagnosis; null once published.</summary>
    public string? LastError { get; set; }
}
