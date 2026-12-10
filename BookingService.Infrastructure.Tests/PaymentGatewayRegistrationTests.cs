using System.Net;
using System.Text;
using BookingService.Application;
using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using BookingService.Infrastructure.Payments;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BookingService.Infrastructure.Tests;

public class PaymentGatewayRegistrationTests
{
    private const string Postgres = "Host=localhost;Port=1;Database=x;Username=x;Password=x";

    [Fact]
    public void Without_a_base_url_there_is_no_payment_gateway()
    {
        var services = Register(new() { ["Payment:InitTimeout"] = "00:00:03" });

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPaymentGateway));
    }

    [Theory]
    [InlineData("http://payment.test", "http://payment.test/init")]
    [InlineData("http://payment.test/", "http://payment.test/init")]
    [InlineData("https://payment.test/api/payments", "https://payment.test/api/payments/init")]
    public async Task The_gateway_calls_init_relative_to_the_base_url(string baseUrl, string expectedInitUrl)
    {
        string? requested = null;
        var services = Register(new() { ["Payment:BaseUrl"] = baseUrl });
        services.AddHttpClient(HttpPaymentGateway.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new RecordingHandler(uri => requested = uri));

        using var provider = services.BuildServiceProvider();
        var result = await provider.GetRequiredService<IPaymentGateway>()
            .InitAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10), [Guid.NewGuid()], 5_100_000, CancellationToken.None);

        Assert.Equal(PaymentCallStatus.Succeeded, result.Status);
        Assert.Equal(expectedInitUrl, requested);
    }

    [Fact]
    public void The_client_has_no_timeout_of_its_own()
    {
        var services = Register(new() { ["Payment:BaseUrl"] = "http://payment.test" });

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpPaymentGateway.HttpClientName);

        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public void The_init_timeout_is_read_from_the_payment_section()
    {
        var services = Register(new()
        {
            ["Payment:BaseUrl"] = "http://payment.test",
            ["Payment:InitTimeout"] = "00:00:03"
        });

        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromSeconds(3), provider.GetRequiredService<PaymentClientOptions>().InitTimeout);
    }

    [Theory]
    [InlineData("Payment:BaseUrl", "not a url")]
    [InlineData("Payment:BaseUrl", "/relative")]
    [InlineData("Payment:BaseUrl", "ftp://payment.test")]
    [InlineData("Payment:InitTimeout", "00:00:00")]
    [InlineData("Payment:InitTimeout", "-00:00:01")]
    public void Invalid_payment_options_fail_at_startup(string key, string value)
    {
        var settings = new Dictionary<string, string?> { ["Payment:BaseUrl"] = "http://payment.test", [key] = value };

        var exception = Assert.ThrowsAny<ArgumentException>(() => Register(settings));

        Assert.Contains(key, exception.Message);
    }

    [Theory]
    [InlineData("00:00:10", 1, 15)]
    [InlineData("00:00:10", 2, 25)]
    [InlineData("00:00:02.500", 1, 8)]
    public void The_database_command_timeout_outlasts_the_whole_capture(
        string captureTimeout,
        int captureAttempts,
        int expectedSeconds)
    {
        var services = new ServiceCollection();
        services.AddApplication(payment: new PaymentOptions
        {
            CaptureTimeout = TimeSpan.Parse(captureTimeout),
            CaptureAttempts = captureAttempts
        });
        services.AddInfrastructure(Configuration(new() { ["ConnectionStrings:DefaultConnection"] = Postgres }));

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Equal(expectedSeconds, scope.ServiceProvider.GetRequiredService<BookingDbContext>().Database.GetCommandTimeout());
    }

    private static ServiceCollection Register(Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(Configuration(settings));
        return services;
    }

    private static IConfiguration Configuration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    private sealed class RecordingHandler(Action<string> record) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            record(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{ "token": "pay_tok_1" }""", Encoding.UTF8, "application/json")
            });
        }
    }
}
