using System.Net;
using System.Text;
using BookingService.Infrastructure.VenueService;

namespace BookingService.Infrastructure.Tests;

public class VenueServiceClientTests
{
    private static readonly Guid VenueId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Map_request_sends_no_token_and_snapshots_seat_labels_and_rows()
    {
        var venueHandler = new QueueHandler(_ => Task.FromResult(MapResponse(VenueId, 7)));
        var client = Client(venueHandler);

        var map = await client.GetMapAsync(VenueId, 7, CancellationToken.None);

        Assert.Null(venueHandler.AuthorizationSchemes.Single());
        Assert.Equal($"/venues/{VenueId}/map?version=7", venueHandler.Paths.Single());
        Assert.Equal(["12", "General"], map!.Seats.Select(seat => seat.Label));
        Assert.Equal(["A", null], map.Seats.Select(seat => seat.Row));
        Assert.Equal(["zone-a", "zone-b"], map.ZoneIds);
    }

    [Fact]
    public async Task Missing_map_returns_null_and_503_exposes_retry_after()
    {
        var venueHandler = new QueueHandler(call =>
        {
            if (call == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            unavailable.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(15));
            return Task.FromResult(unavailable);
        });
        var client = Client(venueHandler);

        Assert.Null(await client.GetMapAsync(VenueId, 7, CancellationToken.None));
        var exception = await Assert.ThrowsAsync<VenueServiceUnavailableException>(
            () => client.GetMapAsync(VenueId, 7, CancellationToken.None));

        Assert.Equal(TimeSpan.FromSeconds(15), exception.RetryAfter);
    }

    [Fact]
    public async Task Map_timeout_is_reported_as_retryable_unavailability()
    {
        var venueHandler = new QueueHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            return MapResponse(VenueId, 7);
        });
        var client = Client(venueHandler, TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAsync<VenueServiceUnavailableException>(
            () => client.GetMapAsync(VenueId, 7, CancellationToken.None));
    }

    private static VenueServiceClient Client(QueueHandler venueHandler, TimeSpan? venueTimeout = null) =>
        new(new HttpClient(venueHandler)
        {
            BaseAddress = new Uri("http://venue.test/"),
            Timeout = venueTimeout ?? Timeout.InfiniteTimeSpan
        });

    private static HttpResponseMessage MapResponse(Guid venueId, int version) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $$"""
            {
              "venueId": "{{venueId}}",
              "version": {{version}},
              "zones": [{ "id": "zone-a" }, { "id": "zone-b" }],
              "seats": [
                { "id": "seat-1", "label": "12", "row": "A", "zone": "zone-a" },
                { "id": "seat-2", "label": "General", "row": null, "zone": "zone-b" }
              ]
            }
            """,
            Encoding.UTF8,
            "application/json")
    };

    private sealed class QueueHandler : HttpMessageHandler
    {
        private readonly Func<int, CancellationToken, Task<HttpResponseMessage>> _respond;

        public QueueHandler(Func<int, Task<HttpResponseMessage>> respond)
            : this((call, _) => respond(call))
        {
        }

        public QueueHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public int CallCount { get; private set; }
        public List<string?> AuthorizationSchemes { get; } = [];
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            AuthorizationSchemes.Add(request.Headers.Authorization?.Scheme);
            Paths.Add(request.RequestUri!.PathAndQuery);
            return _respond(CallCount, cancellationToken);
        }
    }
}
