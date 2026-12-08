using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddEventSeatSnapshot : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE event_seats
            SET "Label" = ltrim(substring("VenueSeatId" from 1 for 8), '0'),
                "Row" = 'A'
            WHERE "VenueSeatId" ~ '^000000(0[1-9]|[1-4][0-9]|50)-0000-0000-0000-000000000000$';

            DO $$
            DECLARE
                unknown_venue_seat_id text;
            BEGIN
                SELECT "VenueSeatId" INTO unknown_venue_seat_id
                FROM event_seats
                WHERE "Label" IS NULL
                LIMIT 1;

                IF FOUND THEN
                    RAISE EXCEPTION
                        'Cannot migrate event_seats: no seat label is known for legacy VenueSeatId %. '
                        'Populate its Label snapshot before retrying; sales and ticket history were not changed.',
                        unknown_venue_seat_id;
                END IF;
            END $$;

            ALTER TABLE event_seats ALTER COLUMN "Label" SET NOT NULL;
            """);

        migrationBuilder.CreateTable(
            name: "event_inventory_snapshots",
            columns: table => new
            {
                EventId = table.Column<Guid>(type: "uuid", nullable: false),
                VenueId = table.Column<Guid>(type: "uuid", nullable: false),
                VenueMapVersion = table.Column<int>(type: "integer", nullable: false),
                PricedZoneIds = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_event_inventory_snapshots", x => x.EventId);
                table.ForeignKey(
                    name: "FK_event_inventory_snapshots_events_EventId",
                    column: x => x.EventId,
                    principalTable: "events",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The source marker removed here cannot be reconstructed. A full rollback also drops the label/row snapshots
        // in VenueStringIdentifiers.Down, whose UUID casts fail if any VenueService id is not a UUID.
        migrationBuilder.DropTable(
            name: "event_inventory_snapshots");

        migrationBuilder.Sql(
            """ALTER TABLE event_seats ALTER COLUMN "Label" DROP NOT NULL;""");
    }
}
