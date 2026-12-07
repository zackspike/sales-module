using System.Net;
using System.Text;
using BookingService.Infrastructure.VenueService;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public class VenueServiceClientTests
{
    private static readonly Guid VenueId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private const string Map = """
        {
          "venueId": "33333333-3333-3333-3333-333333333333",
          "version": 2,
          "createdAt": "2026-01-01T12:00:00Z",
          "stage": { "outline": [] },
          "zones": [],
          "seats": [
            { "id": "s-a-12", "label": "12", "row": "A", "zone": "floor", "position": { "x": 0, "y": 0 } },
            { "id": "s-free", "label": "F", "row": null, "zone": null, "position": { "x": 0, "y": 0 } },
            { "id": "", "label": "bad", "row": null, "zone": "floor", "position": { "x": 0, "y": 0 } }
          ]
        }
        """;

    [Fact]
    public async Task Reads_the_pinned_version_with_a_partner_token_and_reuses_the_token()
    {
        var fake = new FakeServices();
        var client = fake.Client();

        var seats = await client.GetSeatsAsync(VenueId, 2, CancellationToken.None);
        await client.GetSeatsAsync(VenueId, 2, CancellationToken.None);

        Assert.Equal(
            [new("s-a-12", "floor", "12", "A"), new("s-free", null, "F", null)],
            seats);
        Assert.Equal(1, fake.Logins);
        Assert.Equal(["/venues/33333333-3333-3333-3333-333333333333/map?version=2"], fake.MapRequests.Distinct());
        Assert.All(fake.Tokens, token => Assert.Equal("Bearer token-1", token));
        Assert.Equal("""{"username":"booking","password":"s3cret"}""", fake.LoginBodies.Single());
    }

    [Fact]
    public async Task A_refused_token_is_replaced_once()
    {
        var fake = new FakeServices { RefuseToken = "token-1" };

        var seats = await fake.Client().GetSeatsAsync(VenueId, 2, CancellationToken.None);

        Assert.NotNull(seats);
        Assert.Equal(2, fake.Logins);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], fake.Tokens);
    }

    [Fact]
    public async Task An_unknown_venue_or_version_is_null()
    {
        var fake = new FakeServices { MapStatus = HttpStatusCode.NotFound };

        Assert.Null(await fake.Client().GetSeatsAsync(VenueId, 9, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Another_error_throws(HttpStatusCode status)
    {
        var fake = new FakeServices { MapStatus = status };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            fake.Client().GetSeatsAsync(VenueId, 2, CancellationToken.None));
        Assert.Equal(status, exception.StatusCode);
    }

    [Fact]
    public async Task A_refused_login_throws_without_calling_VenueService()
    {
        var fake = new FakeServices { LoginStatus = HttpStatusCode.Unauthorized };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            fake.Client().GetSeatsAsync(VenueId, 2, CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Empty(fake.MapRequests);
    }

    private sealed class FakeServices : HttpMessageHandler, IHttpClientFactory
    {
        public HttpStatusCode LoginStatus { get; init; } = HttpStatusCode.OK;

        public HttpStatusCode MapStatus { get; init; } = HttpStatusCode.OK;

        public string? RefuseToken { get; init; }

        public int Logins { get; private set; }

        public List<string> LoginBodies { get; } = [];

        public List<string> MapRequests { get; } = [];

        public List<string?> Tokens { get; } = [];

        public VenueServiceClient Client()
        {
            var tokens = new AuthTokenProvider(this, new AuthOptions { Username = "booking", Password = "s3cret" });
            var pipeline = new AuthTokenHandler(tokens) { InnerHandler = this };
            return new VenueServiceClient(
                new HttpClient(pipeline) { BaseAddress = new Uri("http://venues.test/") },
                NullLogger<VenueServiceClient>.Instance);
        }

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("http://auth.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/auth/login")
            {
                LoginBodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (LoginStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(LoginStatus);
                }

                Logins++;
                return Json($$"""{"accessToken":"token-{{Logins}}","tokenType":"Bearer","expiresIn":28800}""");
            }

            MapRequests.Add(request.RequestUri.PathAndQuery);
            var token = request.Headers.Authorization?.ToString();
            Tokens.Add(token);
            if (token == $"Bearer {RefuseToken}")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return MapStatus == HttpStatusCode.OK ? Json(Map) : new HttpResponseMessage(MapStatus);
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
