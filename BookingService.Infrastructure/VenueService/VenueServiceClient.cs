using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BookingService.Application.Abstractions;
using BookingService.Domain.Venues;
using BookingService.Infrastructure.Auth;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.VenueService;

public sealed class VenueServiceClient : IVenueMapSource
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly PartnerTokenProvider _tokens;
    private readonly ILogger<VenueServiceClient> _logger;

    public VenueServiceClient(
        HttpClient httpClient,
        PartnerTokenProvider tokens,
        ILogger<VenueServiceClient> logger)
    {
        _httpClient = httpClient;
        _tokens = tokens;
        _logger = logger;
    }

    public async Task<VenueMap?> GetMapAsync(Guid venueId, int version, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await _tokens.GetTokenAsync(cancellationToken);
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"venues/{Uri.EscapeDataString(venueId.ToString())}/map?version={version}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new VenueServiceUnavailableException("VenueService did not answer the map request in time.", null, exception);
            }
            catch (HttpRequestException exception) when (exception.StatusCode is null)
            {
                throw new VenueServiceUnavailableException("VenueService could not be reached for the map request.", null, exception);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    if (attempt == 0)
                    {
                        await _tokens.InvalidateAsync(token, cancellationToken);
                        continue;
                    }

                    _logger.LogWarning("VenueService rejected a refreshed partner token for venue {VenueId}.", venueId);
                    throw new HttpRequestException(
                        "VenueService rejected the partner token after one re-login.",
                        null,
                        HttpStatusCode.Unauthorized);
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadFromJsonAsync<VenueMapResponse>(JsonOptions, cancellationToken)
                        ?? throw new JsonException("VenueService returned an empty venue-map response.");
                    return ToDomain(body, venueId, version);
                }

                if (response.StatusCode is HttpStatusCode.TooManyRequests
                    or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout)
                {
                    throw new VenueServiceUnavailableException(
                        $"VenueService answered {(int)response.StatusCode} to the map request.",
                        RetryAfterOf(response));
                }

                throw new HttpRequestException(
                    $"VenueService answered {(int)response.StatusCode} to the map request.",
                    null,
                    response.StatusCode);
            }
        }

        throw new HttpRequestException("VenueService rejected the partner token after one re-login.", null, HttpStatusCode.Unauthorized);
    }

    private static VenueMap ToDomain(VenueMapResponse body, Guid requestedVenueId, int requestedVersion)
    {
        if (body.VenueId is null
            || !Guid.TryParse(body.VenueId, out var responseVenueId)
            || responseVenueId != requestedVenueId
            || body.Version != requestedVersion
            || body.Zones is null
            || body.Seats is null)
        {
            throw new JsonException("VenueService returned a map that does not match the requested venue and version.");
        }

        var zoneIds = body.Zones.Select(zone =>
        {
            if (zone?.Id is not { Length: > 0 } id)
            {
                throw new JsonException("VenueService returned a map zone without an id.");
            }

            return id;
        }).ToArray();

        var seats = body.Seats.Select(seat =>
        {
            if (seat?.Id is not { Length: > 0 } id || string.IsNullOrWhiteSpace(seat.Label))
            {
                throw new JsonException("VenueService returned a map seat without an id or label.");
            }

            var seatNumber = seat.Row is null ? seat.Label : $"{seat.Row}-{seat.Label}";
            return new VenueSeat(id, seat.Zone, seatNumber);
        }).ToArray();

        return new VenueMap(body.VenueId, body.Version.Value, zoneIds, seats);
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

    private sealed record VenueMapResponse(
        string? VenueId,
        int? Version,
        List<VenueMapZone?>? Zones,
        List<VenueMapSeatDto?>? Seats);

    private sealed record VenueMapZone(string? Id);
}

public sealed class VenueServiceUnavailableException(string message, TimeSpan? retryAfter, Exception? innerException = null)
    : HttpRequestException(message, innerException)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
