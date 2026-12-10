using BookingService.Application.Abstractions;
using BookingService.Application.Purchases.ReadModels;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Purchases;

namespace BookingService.Application.Purchases.Commands;

/// <summary>
/// Gets the payment token of a purchase from Payment's <c>/init</c> and stores it in the session: validates
/// the session and the payment margin (401) and that the purchase holds seats (409) before calling Payment.
/// <para>
/// Payment is always asked, even when the session already has a token: Booking cannot tell whether Payment
/// voided it (attempt limit, ADR-006), and <c>/init</c> is idempotent per purchase and seats, so it returns
/// the same token while it is still valid and a new one when it is <c>VOID</c> or the seats changed
/// (decisions 2 and 3).
/// </para>
/// <para>
/// The amount is the total of every seat the purchase holds, priced by the event's zones.
/// </para>
/// </summary>
public sealed class StartPaymentHandler
{
    private readonly IPurchaseSessionStore _sessions;
    private readonly IEventSeatLockStore _eventSeatLocks;
    private readonly IEventCatalog _eventCatalog;
    private readonly IEventSeatRepository _eventSeats;
    private readonly IPaymentGateway _payment;
    private readonly PaymentOptions _options;

    public StartPaymentHandler(
        IPurchaseSessionStore sessions,
        IEventSeatLockStore eventSeatLocks,
        IEventCatalog eventCatalog,
        IEventSeatRepository eventSeats,
        IPaymentGateway payment,
        PaymentOptions options)
    {
        _sessions = sessions;
        _eventSeatLocks = eventSeatLocks;
        _eventCatalog = eventCatalog;
        _eventSeats = eventSeats;
        _payment = payment;
        _options = options;
    }

    public async Task<StartPaymentResult> HandleAsync(StartPaymentCommand command, CancellationToken cancellationToken)
    {
        using var activity = BookingTelemetry.StartUseCase("StartPayment");
        var result = await HandleCoreAsync(command, cancellationToken);
        BookingTelemetry.Record(activity, BookingTelemetry.Payments, result.Status);
        return result;
    }

    private async Task<StartPaymentResult> HandleCoreAsync(StartPaymentCommand command, CancellationToken cancellationToken)
    {
        var purchase = await _sessions.GetAsync(command.PurchaseId, cancellationToken);
        if (purchase is null)
        {
            return StartPaymentResult.Failed(StartPaymentStatus.SessionExpired);
        }

        var nowUtc = DateTime.UtcNow;
        if (purchase.IsExpired(nowUtc))
        {
            await PurchaseSessionExpiration.ReleaseHeldSeatsAsync(purchase, _eventSeatLocks, cancellationToken);
            return StartPaymentResult.Failed(StartPaymentStatus.SessionExpired);
        }

        // Same margin as "Pagar" (decisions 15 and 24): with less time left, "Pagar" would answer 401 anyway, so a
        // token handed out now would only lead the fan to authorize a card that can never be captured.
        if (purchase.ExpiresAtUtc - nowUtc < _options.PaymentMargin)
        {
            return StartPaymentResult.Failed(StartPaymentStatus.SessionExpired);
        }

        if (purchase.HeldEventSeatIds.Count == 0)
        {
            return StartPaymentResult.Failed(StartPaymentStatus.NoSeatsHeld);
        }

        var amount = await TotalPriceAsync(purchase, cancellationToken);
        var init = await _payment.InitAsync(
            purchase.Id,
            purchase.ExpiresAtUtc,
            purchase.HeldEventSeatIds,
            amount,
            cancellationToken);

        switch (init.Status)
        {
            case PaymentCallStatus.Succeeded when !string.IsNullOrWhiteSpace(init.Token):
                purchase.SetPaymentToken(init.Token);
                await _sessions.SaveAsync(purchase, cancellationToken);
                return StartPaymentResult.Started(new StartedPayment(init.Token, purchase.ExpiresAtUtc));
            case PaymentCallStatus.TimedOut:
                return StartPaymentResult.Failed(StartPaymentStatus.PaymentTimeout);
            default:
                // Down, an invalid answer, or a success without a token: nothing usable came back.
                return StartPaymentResult.Failed(StartPaymentStatus.PaymentUnavailable);
        }
    }

    /// <summary>
    /// A purchase only holds seats of its own event that exist and are priced, so a missing event or seat is an
    /// inconsistency of Booking's data (500), not something the fan can fix.
    /// </summary>
    private async Task<long> TotalPriceAsync(PurchaseSession purchase, CancellationToken cancellationToken)
    {
        var @event = await _eventCatalog.FindAsync(purchase.EventId, cancellationToken)
            ?? throw new InvalidOperationException($"Purchase {purchase.Id} holds seats of event {purchase.EventId}, which Booking does not know.");

        var seats = new List<EventSeat>(purchase.HeldEventSeatIds.Count);
        foreach (var eventSeatId in purchase.HeldEventSeatIds)
        {
            seats.Add(await _eventSeats.GetByIdAsync(purchase.EventId, eventSeatId, cancellationToken)
                ?? throw new InvalidOperationException($"Purchase {purchase.Id} holds event seat {eventSeatId}, which event {purchase.EventId} does not have."));
        }

        return @event.TotalPriceOf(seats);
    }
}
