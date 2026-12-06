using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence.Configurations;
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
    /// <exception cref="EventServiceUnavailableException">
    /// EventService did not answer in time, could not be reached, or answered 429, 502, 503 or 504: retry later.
    /// </exception>
    /// <exception cref="HttpRequestException">EventService answered another error, which is not retried.</exception>
    public async IAsyncEnumerable<Event> GetPublishedEventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var page = 1; ; page++)
        {
            EventPage summaries;
            using (var pageResponse = await GetAsync(
                $"api/v1/events?page={page}&per_page={PageSize}", allowNotFound: false, cancellationToken))
            {
                summaries = await pageResponse.Content.ReadFromJsonAsync<EventPage>(EventServiceEvent.Json, cancellationToken)
                    ?? throw new JsonException($"EventService returned an empty body for page {page} of the events.");
            }

            foreach (var summary in summaries.Items ?? [])
            {
                if (summary?.Id is not { } eventId)
                {
                    _logger.LogWarning("Skipped an event without id on page {Page} of EventService's events.", page);
                    continue;
                }

                using var response = await GetAsync($"api/v1/events/{eventId}", allowNotFound: true, cancellationToken);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }

                EventServiceEvent? source;
                try
                {
                    source = await response.Content.ReadFromJsonAsync<EventServiceEvent>(
                        EventServiceEvent.Json, cancellationToken);
                }
                catch (JsonException)
                {
                    source = null;
                }

                var @event = source?.ToDomain();
                if (@event is null && source?.TextOverLimit() is { } field)
                {
                    _logger.LogWarning(
                        "Skipped event {EventId}: its {Field} is longer than the {MaxLength} characters EventService allows.",
                        eventId,
                        field,
                        EventConfiguration.MaxTextLength);
                    continue;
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

    /// <summary>
    /// GETs <paramref name="uri"/> and returns a successful response (or a 404 when <paramref name="allowNotFound"/>).
    /// Sorts every failure into what EventService's contract lets a client retry (a timeout, 429 or 503) and what it
    /// does not. 502 and 504 come from the gateway, not from EventService (it is restarting, or did not answer in
    /// time), so they are retried like an unreachable service, which gives no answer at all.
    /// </summary>
    private async Task<HttpResponseMessage> GetAsync(string uri, bool allowNotFound, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.GetAsync(uri, cancellationToken);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EventServiceUnavailableException($"EventService did not answer {uri} in time.", null, exception);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is null)
        {
            throw new EventServiceUnavailableException($"EventService could not be reached for {uri}.", null, exception);
        }

        if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
        {
            return response;
        }

        using (response)
        {
            var status = response.StatusCode;
            if (status is HttpStatusCode.TooManyRequests
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.BadGateway
                or HttpStatusCode.GatewayTimeout)
            {
                throw new EventServiceUnavailableException(
                    $"EventService answered {(int)status} to {uri}.", RetryAfterOf(response));
            }

            throw new HttpRequestException($"EventService answered {(int)status} to {uri}.", null, status);
        }
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => (TimeSpan?)null
        };

        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private sealed record EventPage(List<EventSummary?>? Items, int TotalPages);

    private sealed record EventSummary(Guid? Id);
}
