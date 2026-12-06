using System.Text.Json;
using BookingService.Domain.Events;
using BookingService.Infrastructure.EventService;

namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// A message of EventService's <c>events.lifecycle</c> topic: <c>EventPublished</c> or <c>EventUpdated</c>, both
/// carrying the full event. Booking treats both as an upsert, so <c>type</c> is not read.
/// </summary>
internal sealed record EventLifecycleMessage(Guid? EventId, long? Version, EventServiceEvent? Event)
{
    /// <summary>
    /// The event the message carries, or null when the message cannot be read: not JSON, a field Booking needs is
    /// missing, or the envelope's <c>event_id</c> or <c>version</c> differ from the event's.
    /// <paramref name="textOverLimit"/> names the field when the event was refused for a text longer than Booking
    /// stores.
    /// </summary>
    public static Event? TryParse(byte[]? value, out string? textOverLimit)
    {
        textOverLimit = null;
        if (value is null)
        {
            return null;
        }

        EventLifecycleMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<EventLifecycleMessage>(value, EventServiceEvent.Json);
        }
        catch (JsonException)
        {
            return null;
        }

        textOverLimit = message?.Event?.TextOverLimit();
        return message?.Event?.ToDomain() is { } @event
            && message.EventId == @event.Id
            && message.Version == @event.Version
                ? @event
                : null;
    }
}
