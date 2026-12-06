using System.Text;
using System.Text.RegularExpressions;
using BookingService.Domain.Events;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Tests.Support;

namespace BookingService.Infrastructure.Tests;

public class EventLifecycleMessageTests
{
    private static readonly Guid EventId = Guid.Parse("6f1c2a9e-3b7d-4c55-9a1e-2d4f8b6c0a11");

    [Fact]
    public void A_message_carries_the_event_Booking_keeps_with_its_times_in_UTC()
    {
        var @event = Parse(EventJson.Message(EventId, 4, type: "EventPublished"));

        Assert.NotNull(@event);
        Assert.Equal(EventId, @event.Id);
        Assert.Equal(4, @event.Version);
        Assert.Equal("Fuerza Regida - Merida", @event.Name);
        Assert.Equal("Fuerza Regida", @event.Artist);
        Assert.Equal(Guid.Parse("33333333-3333-3333-3333-333333333333"), @event.VenueId);
        Assert.Equal(2, @event.VenueMapVersion);
        Assert.Equal(new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc), @event.StartsAtUtc);
        Assert.Equal(DateTimeKind.Utc, @event.StartsAtUtc.Kind);
        // Sent with -06:00.
        Assert.Equal(new DateTime(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc), @event.SalesStartAtUtc);
        Assert.Equal(DateTimeKind.Utc, @event.SalesStartAtUtc.Kind);
        Assert.Equal(new DateTime(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc), @event.SalesEndAtUtc);
        Assert.Equal(
            [new EventZone("z-pit", "Pit", 65000), new EventZone("z-gen", "General", 30500)],
            @event.Zones);
    }

    [Fact]
    public void An_event_with_no_zones_is_read()
    {
        var json = Regex.Replace(
            EventJson.Event(EventId, 1), "\"zones\": \\[.*?\\],", "\"zones\": [],", RegexOptions.Singleline);

        var @event = Parse(EventJson.Envelope(EventId, 1, json));

        Assert.NotNull(@event);
        Assert.Empty(@event.Zones);
    }

    public static TheoryData<string> Unreadable => new()
    {
        "",
        "not json",
        "[]",
        "null",
        "{}",
        // The envelope does not match its event.
        EventJson.Envelope(Guid.NewGuid(), 4, EventJson.Event(EventId, 4)),
        EventJson.Envelope(EventId, 5, EventJson.Event(EventId, 4)),
        EventJson.Envelope(EventId, 4, "null"),
        // A field Booking needs is missing, null or of the wrong type.
        Without("\"version\": 4,", 4),
        Without("\"artist\": \"Fuerza Regida\",", 4),
        Without("\"venue_map_version\": 2,", 4),
        Without("\"event_starts_at\": \"2026-12-20T03:00:00Z\",", 4),
        Replace("\"sales_window\": {", "\"sales_window\": null, \"old_window\": {"),
        Replace("\"ends_at\": \"2026-12-19T23:00:00Z\"", "\"ends_at\": null"),
        Replace("\"name\": \"Pit\", \"price\": 65000", "\"name\": \"Pit\""),
        Replace("\"venue_id\": \"33333333-3333-3333-3333-333333333333\"", "\"venue_id\": \"not-a-uuid\""),
        Replace("\"version\": 4", "\"version\": \"four\""),
        // Longer than Booking stores: it could never be saved.
        EventJson.Message(EventId, 4, name: new string('n', 201))
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void A_message_that_cannot_be_read_gives_no_event(string message)
    {
        Assert.Null(Parse(message));
    }

    [Fact]
    public void Text_limits_count_characters_as_EventService_and_Postgres_do_not_UTF16_units()
    {
        // 200 characters, 400 UTF-16 units: within EventService's 1-200 limit.
        var name = Emojis(200);
        Assert.Equal(400, name.Length);

        Assert.Equal(name, Parse(EventJson.Message(EventId, 4, name))?.Name);
        Assert.Null(Parse(EventJson.Message(EventId, 4, Emojis(201))));
    }

    [Fact]
    public void A_text_over_the_limit_is_named_apart_from_an_unreadable_message()
    {
        Assert.Null(Parse(EventJson.Message(EventId, 4, name: Emojis(201)), out var name));
        Assert.Equal("name", name);
        Assert.Null(Parse(Replace("\"artist\": \"Fuerza Regida\"", $"\"artist\": \"{Emojis(201)}\""), out var artist));
        Assert.Equal("artist", artist);
        Assert.Null(Parse("not json", out var unreadable));
        Assert.Null(unreadable);
        Assert.NotNull(Parse(EventJson.Message(EventId, 4, name: Emojis(200)), out var none));
        Assert.Null(none);
    }

    [Fact]
    public void A_message_with_no_value_gives_no_event()
    {
        Assert.Null(EventLifecycleMessage.TryParse(null, out _));
    }

    internal static string Emojis(int count) => string.Concat(Enumerable.Repeat("\U0001F3B8", count));

    private static Event? Parse(string message) => Parse(message, out _);

    private static Event? Parse(string message, out string? textOverLimit) =>
        EventLifecycleMessage.TryParse(Encoding.UTF8.GetBytes(message), out textOverLimit);

    private static string Without(string field, long version) =>
        EventJson.Envelope(EventId, version, EventJson.Event(EventId, version).Replace(field, ""));

    private static string Replace(string from, string to)
    {
        var json = EventJson.Event(EventId, 4);
        Assert.Contains(from, json);
        return EventJson.Envelope(EventId, 4, json.Replace(from, to));
    }
}
