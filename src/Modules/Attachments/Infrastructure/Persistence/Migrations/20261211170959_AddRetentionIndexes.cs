using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Attachments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211170959_AddRetentionIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_inbox_messages_processed_at",
            schema: "attachments",
            table: "inbox_messages",
            column: "processed_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_inbox_messages_processed_at",
            schema: "attachments",
            table: "inbox_messages");
    }
}
