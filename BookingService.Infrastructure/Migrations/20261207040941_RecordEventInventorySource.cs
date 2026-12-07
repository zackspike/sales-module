using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <summary>
/// Records on each event the venue and seat map version its inventory was built from, so a new event, or one that
/// changes its venue or map version, gets its seats built from VenueService. Events that already have seats keep
/// them: they are marked as built from the map they pin now.
/// </summary>
public partial class RecordEventInventorySource : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "InventoryVenueId",
            table: "events",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "InventoryVenueMapVersion",
            table: "events",
            type: "integer",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE events SET "InventoryVenueId" = "VenueId", "InventoryVenueMapVersion" = "VenueMapVersion"
            WHERE EXISTS (SELECT 1 FROM event_seats WHERE event_seats."EventId" = events."Id");
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "InventoryVenueId",
            table: "events");

        migrationBuilder.DropColumn(
            name: "InventoryVenueMapVersion",
            table: "events");
    }
}
