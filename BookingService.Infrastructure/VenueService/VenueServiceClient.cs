using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Domain.Venues;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.VenueService;

/// <summary>
/// Reads seat maps from VenueService (<c>GET venues/{id}/map?version=N</c>) with a partner token
/// (<see cref="AuthTokenHandler"/>).
/// </summary>
public sealed class VenueServiceClient : IVenueSeatMap
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly ILogger<VenueServiceClient> _logger;

    public VenueServiceClient(HttpClient httpClient, ILogger<VenueServiceClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <exception cref="HttpRequestException">VenueService or Auth could not be reached or answered an error.</exception>
    public async Task<IReadOnlyList<VenueSeat>?> GetSeatsAsync(Guid venueId, int mapVersion, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync($"venues/{venueId}/map?version={mapVersion}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"VenueService answered {(int)response.StatusCode} to map version {mapVersion} of venue {venueId}.",
                null,
                response.StatusCode);
        }

        var map = await response.Content.ReadFromJsonAsync<MapVersion>(Json, cancellationToken)
            ?? throw new JsonException($"VenueService returned an empty map version {mapVersion} of venue {venueId}.");

        var seats = new List<VenueSeat>();
        foreach (var seat in map.Seats ?? [])
        {
            if (seat is not { Id: { Length: > 0 } id, Label: { Length: > 0 } label })
            {
                _logger.LogWarning("Skipped a seat without id or label in map version {MapVersion} of venue {VenueId}.", mapVersion, venueId);
                continue;
            }

            seats.Add(new VenueSeat(id, seat.Zone, label, seat.Row));
        }

        return seats;
    }

    private sealed record MapVersion(List<MapSeat?>? Seats);

    private sealed record MapSeat(string? Id, string? Label, string? Row, string? Zone);
}
