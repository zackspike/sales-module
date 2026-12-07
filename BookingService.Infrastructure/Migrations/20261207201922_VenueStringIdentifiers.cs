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
                ALTER COLUMN "VenueSeatId" TYPE text USING "VenueSeatId"::text,
                ALTER COLUMN "ZoneId" TYPE text USING "ZoneId"::text;
            """);

        migrationBuilder.AddColumn<string>(
            name: "Label",
            table: "event_seats",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Row",
            table: "event_seats",
            type: "text",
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

        migrationBuilder.Sql("""
            ALTER TABLE "event_seats"
                ALTER COLUMN "VenueSeatId" TYPE uuid USING "VenueSeatId"::uuid,
                ALTER COLUMN "ZoneId" TYPE uuid USING "ZoneId"::uuid;
            """);
    }
}
