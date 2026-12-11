using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Messaging.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211170956_AddRetentionIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_processed_at",
            schema: "messaging",
            table: "outbox_messages",
            column: "processed_at",
            filter: "processed_at IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_inbox_messages_processed_at",
            schema: "messaging",
            table: "inbox_messages",
            column: "processed_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_outbox_messages_processed_at",
            schema: "messaging",
            table: "outbox_messages");

        migrationBuilder.DropIndex(
            name: "ix_inbox_messages_processed_at",
            schema: "messaging",
            table: "inbox_messages");
    }
}
