using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace BookingService.Infrastructure.Tests;

[Collection(PostgresCollection.Name)]
public sealed class MigrationRoundTripTests
{
    private const string PreviousMigration = "20261101063350_AddTicketCodeIndex";
    private const string PreviousInventoryMigration = "20261205044350_AlignEventsWithEventService";

    private readonly PostgresFixture _postgres;

    public MigrationRoundTripTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    [Fact]
    public async Task AddPurchaseSalesAndOutbox_goes_down_and_up_cleanly()
    {
        var connectionString = DatabaseConnectionString("roundtrip");
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connectionString).Options;

        await using var db = new BookingDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousInventoryMigration);
            var eventId = Guid.NewGuid();
            var knownSeatId = Guid.Parse("00000001-0000-0000-0000-000000000000");
            await InsertLegacyEventAndSeatAsync(db, eventId, knownSeatId);

            await db.Database.MigrateAsync();
            Assert.True(await TablesExistAsync(db));
            Assert.True(await SeatSnapshotColumnsExistAsync(db));
            var migratedSeat = await db.EventSeats.SingleAsync(seat => seat.EventId == eventId);
            Assert.Equal(knownSeatId.ToString(), migratedSeat.VenueSeatId);
            Assert.Equal(InMemoryDefaultInventory.DefaultZoneId, migratedSeat.ZoneId);
            Assert.Equal("A-1", migratedSeat.SeatNumber);

            await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            Assert.False(await TablesExistAsync(db));
            Assert.False(await TicketColumnExistsAsync(db));

            await db.Database.MigrateAsync();
            Assert.True(await TablesExistAsync(db));
            Assert.True(await TicketColumnExistsAsync(db));
            Assert.True(await SeatSnapshotColumnsExistAsync(db));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Unknown_legacy_seat_label_stops_the_migration_without_removing_the_seat()
    {
        var connectionString = DatabaseConnectionString("unknownseat");
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connectionString).Options;

        await using var db = new BookingDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousInventoryMigration);
            await InsertLegacyEventAndSeatAsync(
                db,
                Guid.NewGuid(),
                Guid.Parse("99999999-9999-9999-9999-999999999999"));

            var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());

            Assert.Contains("no seat label is known", exception.MessageText, StringComparison.OrdinalIgnoreCase);
            Assert.False(await SeatSnapshotColumnsExistAsync(db));
            Assert.Equal(1L, await ScalarAsync<long>(db, "SELECT count(*) FROM event_seats"));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private string DatabaseConnectionString(string prefix) =>
        new NpgsqlConnectionStringBuilder(_postgres.ConnectionString)
        {
            Database = $"{prefix}_{Guid.NewGuid():N}"
        }.ConnectionString;

    private static async Task InsertLegacyEventAndSeatAsync(BookingDbContext db, Guid eventId, Guid venueSeatId)
    {
        var venueId = Guid.NewGuid();
        var zones = EventConfiguration.SerializeZones(
            [new EventZone(InMemoryDefaultInventory.DefaultZoneId, "General", 50_000)]);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO events ("Id", "Version", "Name", "Artist", "VenueId", "VenueMapVersion",
                                "StartsAtUtc", "SalesStartAtUtc", "SalesEndAtUtc", "Zones")
            VALUES ({eventId}, 1, 'Migration test', 'Artist', {venueId}, 1,
                    {DateTime.UtcNow}, {DateTime.UtcNow.AddDays(-1)}, {DateTime.UtcNow.AddDays(1)},
                    CAST({zones} AS jsonb))
            """);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO event_seats ("Id", "EventId", "VenueSeatId", "ZoneId", "Status")
            VALUES ({Guid.NewGuid()}, {eventId}, {venueSeatId}, {Guid.Parse(InMemoryDefaultInventory.DefaultZoneId)}, 'Available')
            """);
    }

    private static async Task<bool> TablesExistAsync(BookingDbContext db) =>
        await ScalarAsync<bool>(db, "SELECT to_regclass('outbox_messages') IS NOT NULL AND to_regclass('purchase_sales') IS NOT NULL");

    private static async Task<bool> TicketColumnExistsAsync(BookingDbContext db) =>
        await ScalarAsync<bool>(db, """
            SELECT EXISTS (SELECT 1 FROM information_schema.columns
                           WHERE table_name = 'tickets' AND column_name = 'PurchaseSaleIdempotencyKey')
            """);

    private static async Task<bool> SeatSnapshotColumnsExistAsync(BookingDbContext db) =>
        await ScalarAsync<bool>(db, """
            SELECT EXISTS (SELECT 1 FROM information_schema.columns
                           WHERE table_name = 'event_seats' AND column_name = 'SeatNumber')
               AND to_regclass('event_inventory_snapshots') IS NOT NULL
            """);

    // The SQL is a constant of this test, not user input; SqlQuery would send it as a parameter instead of SQL.
#pragma warning disable EF1002
    private static async Task<T> ScalarAsync<T>(BookingDbContext db, string sql) =>
        await db.Database.SqlQueryRaw<T>($"SELECT ({sql}) AS \"Value\"").SingleAsync();
#pragma warning restore EF1002
}
