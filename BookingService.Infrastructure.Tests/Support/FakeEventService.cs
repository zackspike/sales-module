using System.Net;
using System.Text;
using System.Text.Json;

namespace BookingService.Infrastructure.Tests.Support;

/// <summary>
/// EventService's public endpoints in memory: <c>GET api/v1/events</c> (summaries, <see cref="PageSize"/> per
/// page) and <c>GET api/v1/events/{id}</c> (the full event, as <see cref="EventJson"/> writes it).
/// </summary>
public sealed class FakeEventService : HttpMessageHandler
{
    public static readonly Uri BaseAddress = new("http://event-service.test/");

    private readonly List<(Guid Id, string Json)> _events = [];
    private int _listCalls;

    /// <summary>Summaries per page of the list; the real service caps the client's per_page at 100.</summary>
    public int PageSize { get; init; } = 100;

    /// <summary>When set, every request answers this status (with <see cref="RetryAfter"/>, if set).</summary>
    public HttpStatusCode? FailWith { get; set; }

    /// <summary><c>Retry-After</c> in seconds of a <see cref="FailWith"/> answer.</summary>
    public int? RetryAfter { get; set; }

    /// <summary>When true, every request fails as if the service could not be reached.</summary>
    public bool Unreachable { get; set; }

    /// <summary>How long every request takes before it answers.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Events listed but answered 404 when read by id.</summary>
    public HashSet<Guid> Missing { get; } = [];

    public int ListCalls => Volatile.Read(ref _listCalls);

    /// <summary>When each request of the list arrived.</summary>
    public List<DateTime> ListCallTimes { get; } = [];

    public List<string> Requests { get; } = [];

    public void Add(Guid id, string eventJson)
    {
        lock (_events)
        {
            _events.Add((id, eventJson));
        }
    }

    public HttpClient Client() => new(this, disposeHandler: false) { BaseAddress = BaseAddress };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        lock (Requests)
        {
            Requests.Add(uri.PathAndQuery);
        }

        var isList = uri.AbsolutePath == "/api/v1/events";
        if (isList)
        {
            Interlocked.Increment(ref _listCalls);
            lock (ListCallTimes)
            {
                ListCallTimes.Add(DateTime.UtcNow);
            }
        }

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (Unreachable)
        {
            throw new HttpRequestException("Connection refused (event-service.test:80)");
        }

        if (FailWith is { } status)
        {
            var failure = new HttpResponseMessage(status) { Content = new StringContent("""{"error":"failed"}""") };
            if (RetryAfter is { } seconds)
            {
                failure.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return failure;
        }

        List<(Guid Id, string Json)> events;
        lock (_events)
        {
            events = [.. _events];
        }

        if (isList)
        {
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(uri.Query)["page"]!);
            var body = JsonSerializer.Serialize(new
            {
                items = events.Skip((page - 1) * PageSize).Take(PageSize).Select(e => new { id = e.Id }),
                page,
                per_page = PageSize,
                total_items = events.Count,
                total_pages = (events.Count + PageSize - 1) / PageSize
            });
            return Json(body);
        }

        var id = Guid.Parse(uri.Segments[^1]);
        var match = events.LastOrDefault(e => e.Id == id);
        return match.Json is null || Missing.Contains(id)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Json(match.Json);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}

/// <summary>EventService's JSON for an event and for an <c>events.lifecycle</c> message.</summary>
public static class EventJson
{
    public static string Event(Guid id, long version, string name = "Fuerza Regida - Merida") => $$"""
        {
          "id": "{{id}}",
          "version": {{version}},
          "status": "Scheduled",
          "organizer_id": "11111111-1111-1111-1111-111111111111",
          "name": "{{name}}",
          "artist": "Fuerza Regida",
          "tour": null,
          "support_acts": ["Grupo Frontera"],
          "event_starts_at": "2026-12-20T03:00:00Z",
          "doors_open_at": null,
          "description": null,
          "poster_url": null,
          "venue_id": "33333333-3333-3333-3333-333333333333",
          "venue_map_version": 2,
          "currency": "USD",
          "zones": [
            { "venue_zone_id": "z-pit", "name": "Pit", "price": 65000 },
            { "venue_zone_id": "z-gen", "name": "General", "price": 30500 }
          ],
          "sales_window": { "starts_at": "2026-12-01T10:00:00-06:00", "ends_at": "2026-12-19T23:00:00Z" },
          "published_at": "2026-11-21T16:00:42Z",
          "created_at": "2026-11-10T18:22:05Z",
          "updated_at": "2026-11-25T09:14:31Z"
        }
        """;

    public static string Message(Guid id, long version, string name = "Fuerza Regida - Merida", string type = "EventUpdated") =>
        Envelope(id, version, Event(id, version, name), type);

    public static string Envelope(Guid eventId, long version, string eventJson, string type = "EventUpdated") => $$"""
        {
          "type": "{{type}}",
          "event_id": "{{eventId}}",
          "version": {{version}},
          "occurred_at": "2026-11-25T09:14:31Z",
          "event": {{eventJson}}
        }
        """;
}
