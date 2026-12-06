using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <summary>
/// Aligns <c>events</c> with EventService's <c>events.lifecycle</c> contract, which now feeds it: the artist is a
/// name with no id, the venue has no name, and each event keeps EventService's <c>Version</c> (to drop repeated or
/// older messages), the seat map version and the priced zones. Existing columns are renamed, not recreated.
/// </summary>
public partial class AlignEventsWithEventService : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ArtistId",
            table: "events");

        migrationBuilder.DropColumn(
            name: "VenueName",
            table: "events");

        migrationBuilder.RenameColumn(
            name: "ArtistName",
            table: "events",
            newName: "Artist");

        migrationBuilder.RenameColumn(
            name: "EventDateTime",
            table: "events",
            newName: "StartsAtUtc");

        migrationBuilder.RenameColumn(
            name: "EventSalesStartDateTime",
            table: "events",
            newName: "SalesStartAtUtc");

        migrationBuilder.RenameColumn(
            name: "EventSalesEndDateTime",
            table: "events",
            newName: "SalesEndAtUtc");

        migrationBuilder.AddColumn<long>(
            name: "Version",
            table: "events",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<int>(
            name: "VenueMapVersion",
            table: "events",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "Zones",
            table: "events",
            type: "jsonb",
            nullable: false,
            defaultValue: "[]");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Version",
            table: "events");

        migrationBuilder.DropColumn(
            name: "VenueMapVersion",
            table: "events");

        migrationBuilder.DropColumn(
            name: "Zones",
            table: "events");

        migrationBuilder.RenameColumn(
            name: "Artist",
            table: "events",
            newName: "ArtistName");

        migrationBuilder.RenameColumn(
            name: "StartsAtUtc",
            table: "events",
            newName: "EventDateTime");

        migrationBuilder.RenameColumn(
            name: "SalesStartAtUtc",
            table: "events",
            newName: "EventSalesStartDateTime");

        migrationBuilder.RenameColumn(
            name: "SalesEndAtUtc",
            table: "events",
            newName: "EventSalesEndDateTime");

        migrationBuilder.AddColumn<Guid>(
            name: "ArtistId",
            table: "events",
            type: "uuid",
            nullable: false,
            defaultValue: Guid.Empty);

        migrationBuilder.AddColumn<string>(
            name: "VenueName",
            table: "events",
            type: "character varying(200)",
            maxLength: 200,
            nullable: false,
            defaultValue: "");
    }
}
