using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <summary>
/// Adds the W3C trace context the purchase stores with each outbox message, so the relay can publish it in the
/// same trace even though it runs later. Nullable: rows written before this column existed still publish.
/// </summary>
public partial class AddOutboxTraceContext : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "TraceParent",
            table: "outbox_messages",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TraceState",
            table: "outbox_messages",
            type: "character varying(512)",
            maxLength: 512,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TraceParent",
            table: "outbox_messages");

        migrationBuilder.DropColumn(
            name: "TraceState",
            table: "outbox_messages");
    }
}
