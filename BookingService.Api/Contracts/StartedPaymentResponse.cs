using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Contracts;

/// <summary>
/// Response of POST /startpayment.
/// </summary>
/// <param name="Token">Opaque payment token issued by Payment, used by the front end to authorize the card.</param>
/// <param name="ExpiresAt">UTC time when the session (and the token) ends.</param>
public sealed record StartedPaymentResponse(string Token, DateTime ExpiresAt)
{
    public static StartedPaymentResponse From(StartedPayment payment) => new(
        payment.Token,
        payment.ExpiresAtUtc);
}
