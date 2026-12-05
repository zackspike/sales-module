using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

/// <summary>
/// Booking's copy of EventService's events, in the <c>events</c> table.
/// </summary>
public sealed class PostgresEventReplica
{
    private readonly BookingDbContext _dbContext;

    public PostgresEventReplica(BookingDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <summary>
    /// Stores <paramref name="event"/> unless the copy already has its version or a later one. One statement, so
    /// two writers of the same event (another instance, a rebalance, the initial load) can never go back a version.
    /// </summary>
    /// <returns>True if the event was stored; false if it was a repeated or older version.</returns>
    public async Task<bool> UpsertAsync(Event @event, CancellationToken cancellationToken)
    {
        var zones = EventConfiguration.SerializeZones(@event.Zones);

        var rows = await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO events ("Id", "Version", "Name", "Artist", "VenueId", "VenueMapVersion",
                                "StartsAtUtc", "SalesStartAtUtc", "SalesEndAtUtc", "Zones")
            VALUES ({@event.Id}, {@event.Version}, {@event.Name}, {@event.Artist}, {@event.VenueId},
                    {@event.VenueMapVersion}, {@event.StartsAtUtc}, {@event.SalesStartAtUtc}, {@event.SalesEndAtUtc},
                    CAST({zones} AS jsonb))
            ON CONFLICT ("Id") DO UPDATE SET
                "Version" = EXCLUDED."Version",
                "Name" = EXCLUDED."Name",
                "Artist" = EXCLUDED."Artist",
                "VenueId" = EXCLUDED."VenueId",
                "VenueMapVersion" = EXCLUDED."VenueMapVersion",
                "StartsAtUtc" = EXCLUDED."StartsAtUtc",
                "SalesStartAtUtc" = EXCLUDED."SalesStartAtUtc",
                "SalesEndAtUtc" = EXCLUDED."SalesEndAtUtc",
                "Zones" = EXCLUDED."Zones"
            WHERE events."Version" < EXCLUDED."Version"
            """,
            cancellationToken);

        return rows == 1;
    }
}
