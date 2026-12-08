using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <inheritdoc />
public partial class VenueStringIdentifiers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "event_seats"
                ALTER COLUMN "VenueSeatId" TYPE character varying(64) USING "VenueSeatId"::text,
                ALTER COLUMN "ZoneId" TYPE character varying(64) USING "ZoneId"::text;
            """);

        migrationBuilder.AddColumn<string>(
            name: "Label",
            table: "event_seats",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Row",
            table: "event_seats",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Only reversible while every id is still a UUID: once VenueService's string ids (such as <c>seat_A-1</c>) are
    /// stored, the cast back to <c>uuid</c> fails and the rollback stops without changing anything.
    /// </remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Label",
            table: "event_seats");

        migrationBuilder.DropColumn(
            name: "Row",
            table: "event_seats");

        migrationBuilder.Sql("""
            ALTER TABLE "event_seats"
                ALTER COLUMN "VenueSeatId" TYPE uuid USING "VenueSeatId"::uuid,
                ALTER COLUMN "ZoneId" TYPE uuid USING "ZoneId"::uuid;
            """);
    }
}
