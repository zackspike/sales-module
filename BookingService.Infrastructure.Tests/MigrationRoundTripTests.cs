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
    public async Task VenueSeatStringIds_keeps_stored_seats_and_labels_them()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_postgres.ConnectionString)
        {
            Database = $"venueseats_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connectionString).Options;

        await using var db = new BookingDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("20261205044350_AlignEventsWithEventService");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO events ("Id", "Version", "Name", "Artist", "VenueId", "VenueMapVersion", "StartsAtUtc",
                                    "SalesStartAtUtc", "SalesEndAtUtc", "Zones")
                VALUES ('11111111-1111-1111-1111-111111111111', 1, 'E', 'A', '22222222-2222-2222-2222-222222222222', 1,
                        now(), now(), now(), '[]');
                INSERT INTO event_seats ("Id", "EventId", "VenueSeatId", "ZoneId", "Status") VALUES
                    (gen_random_uuid(), '11111111-1111-1111-1111-111111111111', '00000007-0000-0000-0000-000000000000',
                     'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', 'Available'),
                    (gen_random_uuid(), '11111111-1111-1111-1111-111111111111', '33333333-3333-3333-3333-333333333333',
                     'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', 'Sold');
                """);

            await db.Database.MigrateAsync();

            var seats = await db.EventSeats.AsNoTracking().OrderBy(seat => seat.VenueSeatId).ToListAsync();
            Assert.Equal(["00000007-0000-0000-0000-000000000000", "33333333-3333-3333-3333-333333333333"],
                seats.Select(seat => seat.VenueSeatId));
            Assert.Equal(["A-7", "33333333-3333-3333-3333-33333333"], seats.Select(seat => seat.Label));
            Assert.All(seats, seat => Assert.Equal("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", seat.ZoneId));
            Assert.All(seats, seat => Assert.Null(seat.Row));

            // RecordEventInventorySource keeps those seats: the event counts as built from the map it pins.
            Assert.True(await ScalarAsync<bool>(db, """
                SELECT "InventoryVenueId" = "VenueId" AND "InventoryVenueMapVersion" = "VenueMapVersion"
                FROM events WHERE "Id" = '11111111-1111-1111-1111-111111111111'
                """));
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
