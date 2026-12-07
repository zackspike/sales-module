using BookingService.Application.Abstractions;
using BookingService.Domain.EventSeats;
using Microsoft.Extensions.Logging;

namespace BookingService.Application.EventSeats.Commands;

/// <summary>
/// Builds the inventory of every stored event that lacks one, from the seat map version it pins (snapshot on
/// arrival: VenueService is read once per map version, never on the reserve or purchase path). When an event changes
/// its venue or map version before its sales open, its inventory is rebuilt; once they opened, it is kept, because
/// a fan may hold or have bought one of its seats (EventService locks the event when sales open, so this should not
/// happen).
/// </summary>
public sealed class SyncEventInventoriesHandler
{
    private readonly IEventInventoryStore _inventories;
    private readonly IVenueSeatMap _venueSeatMap;
    private readonly IEventSeatsCache _eventSeatsCache;
    private readonly ILogger<SyncEventInventoriesHandler> _logger;

    public SyncEventInventoriesHandler(
        IEventInventoryStore inventories,
        IVenueSeatMap venueSeatMap,
        IEventSeatsCache eventSeatsCache,
        ILogger<SyncEventInventoriesHandler> logger)
    {
        _inventories = inventories;
        _venueSeatMap = venueSeatMap;
        _eventSeatsCache = eventSeatsCache;
        _logger = logger;
    }

    /// <summary>Returns how many inventories were built.</summary>
    /// <remarks>A failure to read VenueService goes up: the caller retries the whole sync later.</remarks>
    public async Task<int> HandleAsync(CancellationToken cancellationToken)
    {
        var built = 0;
        foreach (var (@event, hasInventory) in await _inventories.GetPendingAsync(cancellationToken))
        {
            if (hasInventory && @event.SalesStartAtUtc <= DateTime.UtcNow)
            {
                // ponytail: logged on every sync until EventService reverts the change; it should never happen.
                _logger.LogWarning(
                    "Event {EventId} now pins venue {VenueId} map version {MapVersion} but its sales already opened; "
                    + "its inventory is kept.",
                    @event.Id,
                    @event.VenueId,
                    @event.VenueMapVersion);
                continue;
            }

            var venueSeats = await _venueSeatMap.GetSeatsAsync(@event.VenueId, @event.VenueMapVersion, cancellationToken);
            if (venueSeats is null)
            {
                _logger.LogWarning(
                    "VenueService has no map version {MapVersion} of venue {VenueId}, pinned by event {EventId}; "
                    + "its inventory is retried later.",
                    @event.VenueMapVersion,
                    @event.VenueId,
                    @event.Id);
                continue;
            }

            var seats = EventInventoryFactory.GenerateEventSeats(@event, venueSeats);
            if (!await _inventories.ReplaceAsync(@event, seats, cancellationToken))
            {
                _logger.LogWarning(
                    "Event {EventId} changed its seat map but one of its seats is sold; its inventory is kept.",
                    @event.Id);
                continue;
            }

            await _eventSeatsCache.InvalidateAsync(@event.Id, cancellationToken);
            _logger.LogInformation(
                "Built the inventory of event {EventId}: {Seats} seats from venue {VenueId} map version {MapVersion}.",
                @event.Id,
                seats.Count,
                @event.VenueId,
                @event.VenueMapVersion);
            built++;
        }

        return built;
    }
}
