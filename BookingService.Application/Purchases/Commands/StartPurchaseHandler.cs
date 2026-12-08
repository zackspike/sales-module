using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.Commands;
using BookingService.Application.Purchases.ReadModels;
using BookingService.Domain.Events;
using BookingService.Domain.Purchases;
using BookingService.Domain.Tickets;

namespace BookingService.Application.Purchases.Commands;

/// <summary>
/// Opens the purchase session that governs a purchase of one event: validates the event id and the buyer's
/// name and email (400), checks the event exists (404) and is inside its sales window (409), and
/// stores a new <see cref="PurchaseSession"/> until it expires. From here on the buyer is identified by the
/// purchase id, so no later call carries the email again.
/// </summary>
public sealed class StartPurchaseHandler
{
    private readonly IPurchaseSessionStore _sessions;
    private readonly IEventCatalog _eventCatalog;
    private readonly PurchaseSessionOptions _options;

    public StartPurchaseHandler(
        IPurchaseSessionStore sessions,
        IEventCatalog eventCatalog,
        PurchaseSessionOptions options)
    {
        _sessions = sessions;
        _eventCatalog = eventCatalog;
        _options = options;
    }

    public async Task<StartPurchaseResult> HandleAsync(StartPurchaseCommand command, CancellationToken cancellationToken)
    {
        using var activity = BookingTelemetry.StartUseCase("StartPurchase", command.EventId);
        var result = await HandleCoreAsync(command, cancellationToken);
        BookingTelemetry.Record(activity, BookingTelemetry.PurchaseSessions, result.Status);
        return result;
    }

    private async Task<StartPurchaseResult> HandleCoreAsync(
        StartPurchaseCommand command,
        CancellationToken cancellationToken)
    {
        var errors = NameAndEmailErrorsOf(command);
        if (errors.Count > 0)
        {
            return StartPurchaseResult.Invalid(errors);
        }

        var nowUtc = DateTime.UtcNow;

        var @event = await _eventCatalog.FindAsync(command.EventId, cancellationToken);
        if (@event is null)
        {
            return StartPurchaseResult.Failed(StartPurchaseStatus.EventNotFound);
        }

        // The window is checked when the purchase starts, never when it pays: a session opened in time may
        // still pay after the window closes.
        switch (@event.SalesStateAt(nowUtc))
        {
            case EventSalesState.NotOpen:
                return StartPurchaseResult.Failed(StartPurchaseStatus.SalesNotOpen);
            case EventSalesState.Closed:
                return StartPurchaseResult.Failed(StartPurchaseStatus.SalesClosed);
        }

        var purchase = PurchaseSession.Start(
            command.EventId,
            command.Name.Trim(),
            command.Email.Trim(),
            nowUtc,
            _options.SessionDuration);

        await _sessions.SaveAsync(purchase, cancellationToken);

        return StartPurchaseResult.Started(new StartedPurchase(purchase.Id, purchase.ExpiresAtUtc));
    }

    /// <summary>
    /// Errors keyed by JSON field name (<c>eventId</c>, <c>name</c>, <c>email</c>); empty when the data is valid.
    /// The email rules are the ticket holder's, reused as they are; the name is checked here because the
    /// purchase calls the field <c>name</c> while a ticket calls it <c>fullName</c>.
    /// </summary>
    private static Dictionary<string, string[]> NameAndEmailErrorsOf(StartPurchaseCommand command)
    {
        var errors = new Dictionary<string, string[]>();

        if (command.EventId == Guid.Empty)
        {
            errors["eventId"] = ["eventId is required."];
        }

        if (string.IsNullOrWhiteSpace(command.Name))
        {
            errors["name"] = ["name is required."];
        }
        else if (command.Name.Trim().Length > Ticket.MaxHolderFullNameLength)
        {
            errors["name"] = [$"name must be at most {Ticket.MaxHolderFullNameLength} characters."];
        }

        foreach (var (field, messages) in TicketHolderValidator.ValidateEmail(command.Email))
        {
            errors[field] = messages;
        }

        return errors;
    }
}
