namespace BookingService.Api.Middleware;

/// <summary>
/// The purchase cookie: POST /purchase issues it with the purchaseId under Booking's path base, and it expires with the session.
/// The front end neither reads nor writes it; no endpoint receives the purchaseId in the route or body.
/// </summary>
internal static class PurchaseCookie
{
    // Decision 18 of the integration plan: "purchaseId" for now. Change it only here.
    public const string Name = "purchaseId";

    /// <summary>
    /// The purchaseId in the cookie, or <see cref="Guid.Empty"/> if it is missing or not a GUID.
    /// The use cases answer SessionExpired (401) for it.
    /// </summary>
    public static Guid ReadPurchaseId(HttpRequest request)
    {
        var value = request.Cookies[Name];
        return Guid.TryParse(value, out var purchaseId) ? purchaseId : Guid.Empty;
    }

    public static void Write(HttpResponse response, Guid purchaseId, DateTime expiresAtUtc)
    {
        var expires = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc));

        response.Cookies.Append(Name, purchaseId.ToString("D"), new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            // The gateway keeps /booking (PathBase), and / is the gateway's; on the internal domain and
            // locally there is no prefix and / is Booking's own host.
            Path = response.HttpContext.Request.PathBase.HasValue ? response.HttpContext.Request.PathBase.Value : "/",
            Expires = expires,
            IsEssential = true
        });
    }
}
