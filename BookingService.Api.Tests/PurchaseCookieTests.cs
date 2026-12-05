using BookingService.Api.Middleware;
using Microsoft.AspNetCore.Http;

namespace BookingService.Api.Tests;

/// <summary>
/// The purchase cookie follows Booking's path base: /booking through the gateway, whose / is reserved,
/// and / on the internal domain and locally, where routes carry no prefix.
/// </summary>
public sealed class PurchaseCookieTests
{
    [Theory]
    [InlineData("/booking", "path=/booking")]
    [InlineData("", "path=/")]
    public void Cookie_path_is_the_request_path_base(string pathBase, string expectedPath)
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = pathBase;

        PurchaseCookie.Write(context.Response, Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10));

        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains($"; {expectedPath};", setCookie, StringComparison.OrdinalIgnoreCase);
    }
}
