namespace BookingService.Infrastructure.Payments;

/// <summary>
/// What only the Payment client needs, from the <c>Payment</c> configuration section. The capture timeout and
/// attempts are not here: they come from <see cref="Application.Purchases.PaymentOptions"/>, the same values the
/// payment margin of "Pagar" is computed from (decision 15), so the client and the margin can never disagree.
/// </summary>
public sealed class PaymentClientOptions
{
    /// <summary>
    /// Base URL of Payment (<c>Payment:BaseUrl</c>), e.g. <c>http://localhost:3001/</c> for the WireMock mock.
    /// <c>/init</c> and <c>/capture</c> are resolved relative to it, so a path prefix is kept.
    /// </summary>
    public string? BaseUrl { get; init; }

    /// <summary>
    /// How long Booking waits for Payment's <c>/init</c> (<c>Payment:InitTimeout</c>).
    /// </summary>
    public TimeSpan InitTimeout { get; init; } = TimeSpan.FromSeconds(5);
}
