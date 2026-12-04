using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BookingService.Api.Tests;

/// <summary>
/// Covers GET /health/ready: 503 while a configured dependency is unreachable, without leaking how to reach it,
/// and 200 with the in-memory fallbacks. Nothing listens on port 1, so no Docker is needed.
/// </summary>
public sealed class ReadinessTests
{
    private const string UnreachablePostgres = "Host=127.0.0.1;Port=1;Username=booking;Password=secret-pw;Timeout=1";
    private const string UnreachableRedis = "127.0.0.1:1,password=secret-pw,connectTimeout=500";

    [Fact]
    public async Task Without_dependencies_the_service_is_ready()
    {
        var (status, body) = await GetReadyAsync(postgres: null, redis: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body.RootElement.GetProperty("status").GetString());
        Assert.Empty(body.RootElement.GetProperty("checks").EnumerateObject());
    }

    [Theory]
    [InlineData(UnreachablePostgres, null, "postgresql")]
    [InlineData(null, UnreachableRedis, "redis")]
    public async Task An_unreachable_dependency_makes_it_not_ready_without_leaking_its_connection(
        string? postgres, string? redis, string check)
    {
        var (status, body) = await GetReadyAsync(postgres, redis);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("Unhealthy", body.RootElement.GetProperty("checks").GetProperty(check).GetString());
        var raw = body.RootElement.GetRawText();
        Assert.DoesNotContain("127.0.0.1", raw);
        Assert.DoesNotContain("secret-pw", raw);
    }

    [Fact]
    public async Task Liveness_is_unchanged_while_a_dependency_is_down()
    {
        using var host = new Host(UnreachablePostgres, redis: null);

        var response = await host.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"ok"}""", await response.Content.ReadAsStringAsync());
    }

    private static async Task<(HttpStatusCode Status, JsonDocument Body)> GetReadyAsync(string? postgres, string? redis)
    {
        using var host = new Host(postgres, redis);
        var response = await host.CreateClient().GetAsync("/health/ready");
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()));
    }

    private sealed class Host(string? postgres, string? redis) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development: no migration on startup and no appsettings.Development.json connection strings.
            builder.UseEnvironment("Testing");
            // UseSetting, not ConfigureAppConfiguration: Program reads the connection strings while it registers
            // services, before the configuration callbacks of the factory are applied. An empty value also hides
            // the ConnectionStrings__Redis that CI exports.
            builder.UseSetting("ConnectionStrings:DefaultConnection", postgres ?? "");
            builder.UseSetting("ConnectionStrings:Redis", redis ?? "");
        }
    }
}
