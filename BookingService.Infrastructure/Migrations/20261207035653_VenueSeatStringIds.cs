using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <summary>
/// Stores VenueService's seat and zone ids as they are (strings, <c>^[A-Za-z0-9_-]{1,64}$</c>) and keeps each
/// seat's label and row from the pinned seat map, so reads no longer look the seat up in a catalog.
/// </summary>
public partial class VenueSeatStringIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "ZoneId",
            table: "event_seats",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AlterColumn<string>(
            name: "VenueSeatId",
            table: "event_seats",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<string>(
            name: "Label",
            table: "event_seats",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        // Seats stored so far reference the in-memory catalog (InMemoryVenueSeatCatalog), whose seat
        // NNNNNNNN-0000-0000-0000-000000000000 is labelled A-N; any other id keeps the id as its label.
        migrationBuilder.Sql("""
            UPDATE event_seats
            SET "Label" = CASE
                WHEN "VenueSeatId" ~ '^[0-9]{8}-0000-0000-0000-000000000000$'
                    THEN 'A-' || CAST(split_part("VenueSeatId", '-', 1) AS integer)
                ELSE left("VenueSeatId", 32)
            END;
            """);

        migrationBuilder.AlterColumn<string>(
            name: "Label",
            table: "event_seats",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(32)",
            oldMaxLength: 32,
            oldNullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Row",
            table: "event_seats",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Label",
            table: "event_seats");

        migrationBuilder.DropColumn(
            name: "Row",
            table: "event_seats");

        // Fails if a seat already has a VenueService id that is not a UUID.
        migrationBuilder.Sql("""
            ALTER TABLE event_seats
                ALTER COLUMN "ZoneId" TYPE uuid USING "ZoneId"::uuid,
                ALTER COLUMN "VenueSeatId" TYPE uuid USING "VenueSeatId"::uuid;
            """);
    }
}
