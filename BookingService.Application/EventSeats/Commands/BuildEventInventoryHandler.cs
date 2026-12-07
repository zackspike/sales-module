using BookingService.Application.Abstractions;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using Microsoft.Extensions.Logging;

namespace BookingService.Application.EventSeats.Commands;

public sealed class BuildEventInventoryHandler
{
    private readonly IEventCatalog _events;
    private readonly IEventSeatRepository _seats;
    private readonly IVenueMapSource _venueMaps;
    private readonly IEventSeatsCache _cache;
    private readonly ILogger<BuildEventInventoryHandler> _logger;

    public BuildEventInventoryHandler(
        IEventCatalog events,
        IEventSeatRepository seats,
        IVenueMapSource venueMaps,
        IEventSeatsCache cache,
        ILogger<BuildEventInventoryHandler> logger)
    {
        _events = events;
        _seats = seats;
        _venueMaps = venueMaps;
        _cache = cache;
        _logger = logger;
    }

    public async Task<BuildEventInventoryStatus> HandleAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var @event = await _events.GetByIdAsync(eventId, cancellationToken);
        if (@event is null)
        {
            return BuildEventInventoryStatus.EventNotFound;
        }

        var currentSnapshot = await _seats.GetInventorySnapshotAsync(eventId, cancellationToken);
        var desiredSnapshot = new EventInventorySnapshot(eventId, @event.VenueId, @event.VenueMapVersion);
        if (currentSnapshot == desiredSnapshot)
        {
            return BuildEventInventoryStatus.Unchanged;
        }

        var currentSeats = await _seats.GetByEventAsync(eventId, cancellationToken);
        var hasTickets = await _seats.HasTicketsAsync(eventId, cancellationToken);
        if (!EventInventoryFactory.CanReplaceInventory(
                @event, currentSnapshot, currentSeats, hasTickets, DateTime.UtcNow))
        {
            var status = currentSnapshot is null
                ? BuildEventInventoryStatus.ManualInventoryProtected
                : BuildEventInventoryStatus.RebuildNotAllowed;
            _logger.LogWarning(
                "Keeping event {EventId}'s existing seat inventory: it has sold seats or tickets, or its sales window has started.",
                eventId);
            return status;
        }

        var map = await _venueMaps.GetMapAsync(@event.VenueId, @event.VenueMapVersion, cancellationToken);
        if (map is null)
        {
            return BuildEventInventoryStatus.MapUnavailable;
        }

        var replacement = EventInventoryFactory.GenerateEventSeats(@event, map);
        if (!await _seats.TryReplaceInventoryAsync(@event, currentSnapshot, replacement, cancellationToken))
        {
            _logger.LogWarning(
                "Did not replace event {EventId}'s inventory because its event version or sale state changed during the build.",
                eventId);
            return BuildEventInventoryStatus.ChangedDuringBuild;
        }

        await _cache.InvalidateAsync(eventId, cancellationToken);
        return BuildEventInventoryStatus.Built;
    }
}

public enum BuildEventInventoryStatus
{
    Built,
    Unchanged,
    EventNotFound,
    MapUnavailable,
    ManualInventoryProtected,
    RebuildNotAllowed,
    ChangedDuringBuild
}
