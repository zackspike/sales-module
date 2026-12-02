using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingService.Infrastructure.Migrations;

/// <summary>
/// Adds outbox_messages.PartitionKey, the broker key of each message (the event id for ticketSold). Messages
/// already pending keep it null and are published without a key.
/// </summary>
public partial class AddOutboxPartitionKey : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PartitionKey",
            table: "outbox_messages",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PartitionKey",
            table: "outbox_messages");
    }
}
