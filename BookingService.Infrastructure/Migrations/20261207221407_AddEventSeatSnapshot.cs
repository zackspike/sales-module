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
            ALTER TABLE event_seats
                ALTER COLUMN "ZoneId" TYPE character varying(64) USING "ZoneId"::text,
                ALTER COLUMN "VenueSeatId" TYPE character varying(64) USING "VenueSeatId"::text;
            """);

        migrationBuilder.AddColumn<string>(
            name: "SeatNumber",
            table: "event_seats",
            type: "text",
            nullable: true);

        migrationBuilder.Sql(
            """
            UPDATE event_seats
            SET "SeatNumber" = 'A-' || ltrim(substring("VenueSeatId" from 1 for 8), '0')
            WHERE "VenueSeatId" ~ '^000000(0[1-9]|[1-4][0-9]|50)-0000-0000-0000-000000000000$';

            DO $$
            DECLARE
                unknown_venue_seat_id text;
            BEGIN
                SELECT "VenueSeatId" INTO unknown_venue_seat_id
                FROM event_seats
                WHERE "SeatNumber" IS NULL
                LIMIT 1;

                IF FOUND THEN
                    RAISE EXCEPTION
                        'Cannot migrate event_seats: no seat label is known for legacy VenueSeatId %. '
                        'Populate its SeatNumber snapshot before retrying; sales and ticket history were not changed.',
                        unknown_venue_seat_id;
                END IF;
            END $$;

            ALTER TABLE event_seats ALTER COLUMN "SeatNumber" SET NOT NULL;
            """);

        migrationBuilder.CreateTable(
            name: "event_inventory_snapshots",
            columns: table => new
            {
                EventId = table.Column<Guid>(type: "uuid", nullable: false),
                VenueId = table.Column<Guid>(type: "uuid", nullable: false),
                VenueMapVersion = table.Column<int>(type: "integer", nullable: false)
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
        // Rollback drops the venue-map source marker and the snapshotted seat labels; neither can be reconstructed
        // from the old schema. The UUID casts also fail if any VenueService seat or zone id is not a UUID.
        migrationBuilder.DropTable(
            name: "event_inventory_snapshots");

        migrationBuilder.DropColumn(
            name: "SeatNumber",
            table: "event_seats");

        migrationBuilder.Sql(
            """
            ALTER TABLE event_seats
                ALTER COLUMN "ZoneId" TYPE uuid USING "ZoneId"::uuid,
                ALTER COLUMN "VenueSeatId" TYPE uuid USING "VenueSeatId"::uuid;
            """);
    }
}
