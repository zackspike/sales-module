using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Contracts;

/// <summary>
/// Response of POST /purchase/pay.
/// </summary>
/// <param name="PurchaseId">Identifier of the purchase session that was paid.</param>
/// <param name="Tickets">Tickets issued, one per seat sold.</param>
public sealed record ConfirmedPurchaseResponse(Guid PurchaseId, IReadOnlyList<TicketResponse> Tickets)
{
    public static ConfirmedPurchaseResponse From(ConfirmedPurchase purchase) => new(
        purchase.PurchaseId,
        purchase.Tickets.Select(TicketResponse.From).ToList());
}
