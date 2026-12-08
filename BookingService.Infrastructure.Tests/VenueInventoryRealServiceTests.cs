using BookingService.Domain.EventSeats;
using BookingService.Infrastructure.EventService;
using BookingService.Infrastructure.VenueService;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public sealed class VenueInventoryRealServiceFactAttribute : FactAttribute
{
    public VenueInventoryRealServiceFactAttribute()
    {
        if (new[]
            {
                "VenueService__BaseUrl",
                "EventService__BaseUrl",
                "VENUE_INVENTORY_TEST_EVENT_ID"
            }.Any(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))))
        {
            Skip = "Set VenueService/EventService settings and VENUE_INVENTORY_TEST_EVENT_ID to run the real-service smoke test.";
        }
    }
}

public sealed class VenueInventoryRealServiceTests
{
    [VenueInventoryRealServiceFact]
    public async Task Published_event_builds_seats_from_its_real_pinned_venue_map()
    {
        var targetEventId = Guid.Parse(Environment.GetEnvironmentVariable("VENUE_INVENTORY_TEST_EVENT_ID")!);
        var eventServiceUrl = BaseUrl(Environment.GetEnvironmentVariable("EventService__BaseUrl")!);
        using var eventHttpClient = new HttpClient { BaseAddress = eventServiceUrl, Timeout = TimeSpan.FromSeconds(15) };
        var eventClient = new EventServiceClient(eventHttpClient, NullLogger<EventServiceClient>.Instance);

        BookingService.Domain.Events.Event? targetEvent = null;
        await foreach (var @event in eventClient.GetPublishedEventsAsync(CancellationToken.None))
        {
            if (@event.Id == targetEventId)
            {
                targetEvent = @event;
                break;
            }
        }

        Assert.NotNull(targetEvent);

        var venueBaseUrl = BaseUrl(Environment.GetEnvironmentVariable("VenueService__BaseUrl")!);
        using var venueHttpClient = new HttpClient
        {
            BaseAddress = venueBaseUrl,
            Timeout = TimeSpan.FromSeconds(10)
        };
        var venueClient = new VenueServiceClient(venueHttpClient);

        var map = await venueClient.GetMapAsync(
            targetEvent!.VenueId,
            targetEvent.VenueMapVersion,
            CancellationToken.None);

        Assert.NotNull(map);
        Assert.NotEmpty(EventInventoryFactory.GenerateEventSeats(targetEvent, map));
    }

    private static Uri BaseUrl(string value)
    {
        var uri = new Uri(value, UriKind.Absolute);
        return uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }
}
