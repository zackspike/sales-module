using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace BookingService.Api.Tests;

/// <summary>
/// Covers the gateway prefix: Traefik keeps /booking in the path, so the Api serves its routes under the
/// PathBase setting and still without it (internal domain, local runs).
/// </summary>
public sealed class PathBaseTests
{
    [Theory]
    [InlineData("/booking/health", HttpStatusCode.OK)]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/other/health", HttpStatusCode.NotFound)]
    public async Task Routes_are_served_under_the_path_base_and_without_it(string path, HttpStatusCode expected)
    {
        using var host = new PrefixedHost();

        var response = await host.CreateClient().GetAsync(path);

        Assert.Equal(expected, response.StatusCode);
    }

    private sealed class PrefixedHost : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development, and no connection strings: the in-memory stores, as in TracingTests.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PathBase"] = "/booking",
                    ["ConnectionStrings:DefaultConnection"] = null,
                    ["ConnectionStrings:Redis"] = null
                }));
        }
    }
}
