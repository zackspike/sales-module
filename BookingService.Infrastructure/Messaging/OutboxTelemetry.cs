using System.Diagnostics;

namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// The <see cref="System.Diagnostics"/> source of Booking's Kafka spans: the outbox relay's producer spans and the
/// <c>events.lifecycle</c> consumer's spans. It is BCL only: the OpenTelemetry SDK stays in
/// <c>BookingService.Api</c>, whose <c>AddObservability</c> registers this source.
/// Without a listener <see cref="ActivitySource.StartActivity(string, ActivityKind, ActivityContext)"/> returns
/// null and messages are published and consumed without a trace, which keeps <c>dotnet test</c> and
/// <c>dotnet swagger tofile</c> working without a collector.
/// </summary>
public static class OutboxTelemetry
{
    /// <summary>Name the Api registers with the tracer provider.</summary>
    public const string ActivitySourceName = "BookingService.Messaging";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
