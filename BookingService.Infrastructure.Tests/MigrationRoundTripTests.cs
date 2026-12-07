using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace BookingService.Infrastructure.Tests;

[Collection(PostgresCollection.Name)]
public sealed class MigrationRoundTripTests
{
    private const string PreviousMigration = "20261101063350_AddTicketCodeIndex";
    private const string BeforeVenueIdentifierMigration = "20261205044350_AlignEventsWithEventService";

    private readonly PostgresFixture _postgres;

    public MigrationRoundTripTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    [Fact]
    public async Task AddPurchaseSalesAndOutbox_goes_down_and_up_cleanly()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_postgres.ConnectionString)
        {
            Database = $"roundtrip_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connectionString).Options;

        await using var db = new BookingDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            Assert.True(await TablesExistAsync(db));

            await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            Assert.False(await TablesExistAsync(db));
            Assert.False(await TicketColumnExistsAsync(db));

            await db.Database.MigrateAsync();
            Assert.True(await TablesExistAsync(db));
            Assert.True(await TicketColumnExistsAsync(db));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Venue_identifier_migration_preserves_legacy_rows_and_the_unique_index()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_postgres.ConnectionString)
        {
            Database = $"venue_ids_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connectionString).Options;
        var eventId = Guid.NewGuid();
        var seatId = Guid.NewGuid();
        var oldVenueSeatId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var oldZoneId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        await using var db = new BookingDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforeVenueIdentifierMigration);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO events
                    ("Id", "Name", "Artist", "VenueId", "Version", "VenueMapVersion", "StartsAtUtc", "SalesStartAtUtc", "SalesEndAtUtc", "Zones")
                VALUES ({0}, 'Legacy event', 'Artist', {1}, 1, 3, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, '[]'::jsonb)
                """,
                eventId,
                Guid.NewGuid());
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO event_seats ("Id", "EventId", "VenueSeatId", "ZoneId", "Status")
                VALUES ({0}, {1}, {2}, {3}, 'Available')
                """,
                seatId,
                eventId,
                oldVenueSeatId,
                oldZoneId);

            await db.Database.MigrateAsync();

            var preserved = await db.EventSeats.AsNoTracking().SingleAsync(seat => seat.Id == seatId);
            Assert.Equal(oldVenueSeatId.ToString(), preserved.VenueSeatId);
            Assert.Equal(oldZoneId.ToString(), preserved.ZoneId);
            Assert.Null(preserved.Label);
            Assert.Null(preserved.Row);
            Assert.True(await ScalarAsync<bool>(db,
                """SELECT to_regclass('"IX_event_seats_EventId_VenueSeatId"') IS NOT NULL"""));
            Assert.True(await ScalarAsync<bool>(db,
                "SELECT indexdef LIKE '%UNIQUE%' FROM pg_indexes WHERE indexname = 'IX_event_seats_EventId_VenueSeatId'"));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<bool> TablesExistAsync(BookingDbContext db) =>
        await ScalarAsync<bool>(db, "SELECT to_regclass('outbox_messages') IS NOT NULL AND to_regclass('purchase_sales') IS NOT NULL");

    private static async Task<bool> TicketColumnExistsAsync(BookingDbContext db) =>
        await ScalarAsync<bool>(db, """
            SELECT EXISTS (SELECT 1 FROM information_schema.columns
                           WHERE table_name = 'tickets' AND column_name = 'PurchaseSaleIdempotencyKey')
            """);

    // The SQL is a constant of this test, not user input; SqlQuery would send it as a parameter instead of SQL.
#pragma warning disable EF1002
    private static async Task<T> ScalarAsync<T>(BookingDbContext db, string sql) =>
        await db.Database.SqlQueryRaw<T>($"SELECT ({sql}) AS \"Value\"").SingleAsync();
#pragma warning restore EF1002
}
