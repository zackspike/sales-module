using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BookingService.Application;

/// <summary>
/// The use cases' spans and outcome counters. BCL only (<see cref="System.Diagnostics"/>): the OpenTelemetry SDK
/// stays in <c>BookingService.Api</c>, whose <c>AddObservability</c> registers <see cref="Name"/> as a source and
/// a meter. Without a listener nothing is recorded, so tests need no collector.
/// Counters are labelled only by the result status enum (low cardinality); event and seat ids go on spans only,
/// and never the purchase id, the buyer's name or email, or a payment token.
/// </summary>
public static class BookingTelemetry
{
    /// <summary>Name of both the <see cref="ActivitySource"/> and the <see cref="Meter"/>.</summary>
    public const string Name = "BookingService";

    /// <summary>Tag holding the use case's result status, on its span and on its counter.</summary>
    public const string StatusTag = "status";

    internal static readonly ActivitySource ActivitySource = new(Name);

    private static readonly Meter Meter = new(Name);

    internal static readonly Counter<long> PurchaseSessions = Meter.CreateCounter<long>(
        "booking.purchase.sessions", description: "Purchase sessions requested, by StartPurchaseStatus.");

    internal static readonly Counter<long> SeatReservations = Meter.CreateCounter<long>(
        "booking.seat.reservations", description: "Seat holds, by HoldSeatStatus.");

    internal static readonly Counter<long> SeatReleases = Meter.CreateCounter<long>(
        "booking.seat.releases", description: "Seat releases, by ReleaseHeldSeatStatus.");

    internal static readonly Counter<long> Payments = Meter.CreateCounter<long>(
        "booking.payments", description: "Payment starts, by StartPaymentStatus.");

    internal static readonly Counter<long> Purchases = Meter.CreateCounter<long>(
        "booking.purchases", description: "Purchase confirmations (capture and sale), by ConfirmPurchaseStatus.");

    internal static readonly Counter<long> PurchaseReads = Meter.CreateCounter<long>(
        "booking.purchase.reads", description: "Purchase session reads (GET /purchase), by GetPurchaseStatus.");

    internal static readonly Counter<long> PostCommitStoreFailures = Meter.CreateCounter<long>(
        "booking.purchase.store_failures",
        description: "Stores that could not be updated after a committed sale, by store.");

    /// <summary>Starts the use case's span; null when nothing listens.</summary>
    internal static Activity? StartUseCase(string useCase, Guid? eventId = null, Guid? eventSeatId = null)
    {
        var activity = ActivitySource.StartActivity(useCase);
        if (activity is not null)
        {
            if (eventId is { } eventIdValue)
            {
                activity.SetTag("booking.event.id", eventIdValue.ToString());
            }

            if (eventSeatId is { } eventSeatIdValue)
            {
                activity.SetTag("booking.event_seat.id", eventSeatIdValue.ToString());
            }
        }

        return activity;
    }

    /// <summary>Counts the outcome and tags the span with it.</summary>
    internal static void Record<TStatus>(Activity? activity, Counter<long> counter, TStatus status)
        where TStatus : struct, Enum
    {
        var value = status.ToString();
        counter.Add(1, new KeyValuePair<string, object?>(StatusTag, value));
        activity?.SetTag(StatusTag, value);
    }
}
