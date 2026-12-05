using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BookingService.Domain.Events;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.EventService;

/// <summary>
/// Reads the published events from EventService's public endpoints (no token), to load the current state before
/// consuming <c>events.lifecycle</c>. The base address is <c>EventService:BaseUrl</c>.
/// </summary>
public sealed class EventServiceClient
{
    /// <summary>The most summaries EventService returns per page.</summary>
    public const int PageSize = 100;

    private readonly HttpClient _httpClient;
    private readonly ILogger<EventServiceClient> _logger;

    public EventServiceClient(HttpClient httpClient, ILogger<EventServiceClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Every published event that has not started yet, in full. The list only has summaries (no version or zones),
    /// so each event is read again by id. An event published while paging may be missed or returned twice: its
    /// <c>EventPublished</c> message is still in the topic, and applying it twice changes nothing.
    /// An event that cannot be read is logged and skipped, like a message that cannot be read.
    /// </summary>
    /// <exception cref="HttpRequestException">EventService did not answer, or answered with an error.</exception>
    public async IAsyncEnumerable<Event> GetPublishedEventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var page = 1; ; page++)
        {
            var summaries = await _httpClient.GetFromJsonAsync<EventPage>(
                    $"api/v1/events?page={page}&per_page={PageSize}", EventServiceEvent.Json, cancellationToken)
                ?? throw new HttpRequestException($"EventService returned an empty body for page {page} of the events.");

            foreach (var summary in summaries.Items ?? [])
            {
                if (summary?.Id is not { } eventId)
                {
                    _logger.LogWarning("Skipped an event without id on page {Page} of EventService's events.", page);
                    continue;
                }

                using var response = await _httpClient.GetAsync($"api/v1/events/{eventId}", cancellationToken);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }

                response.EnsureSuccessStatusCode();
                Event? @event;
                try
                {
                    @event = (await response.Content.ReadFromJsonAsync<EventServiceEvent>(
                        EventServiceEvent.Json, cancellationToken))?.ToDomain();
                }
                catch (JsonException)
                {
                    @event = null;
                }

                if (@event is null || @event.Id != eventId)
                {
                    _logger.LogWarning("Skipped event {EventId}: EventService returned it in a form Booking cannot read.", eventId);
                    continue;
                }

                yield return @event;
            }

            if (page >= summaries.TotalPages)
            {
                yield break;
            }
        }
    }

    private sealed record EventPage(List<EventSummary?>? Items, int TotalPages);

    private sealed record EventSummary(Guid? Id);
}
