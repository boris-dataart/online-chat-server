using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Identity.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211170940_AddRetentionIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_processed_at",
            schema: "identity",
            table: "outbox_messages",
            column: "processed_at",
            filter: "processed_at IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_outbox_messages_processed_at",
            schema: "identity",
            table: "outbox_messages");
    }
}
