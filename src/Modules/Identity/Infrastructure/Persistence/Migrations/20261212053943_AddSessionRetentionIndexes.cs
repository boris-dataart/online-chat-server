using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Identity.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261212053943_AddSessionRetentionIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_sessions_expires_at",
            schema: "identity",
            table: "sessions",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ix_sessions_revoked_at",
            schema: "identity",
            table: "sessions",
            column: "revoked_at",
            filter: "revoked_at IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_sessions_unused_created_at",
            schema: "identity",
            table: "sessions",
            column: "created_at",
            filter: "revoked_at IS NULL AND last_seen_at <= created_at");

        migrationBuilder.CreateIndex(
            name: "ix_password_reset_tokens_expires_at",
            schema: "identity",
            table: "password_reset_tokens",
            column: "expires_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_sessions_expires_at",
            schema: "identity",
            table: "sessions");

        migrationBuilder.DropIndex(
            name: "ix_sessions_revoked_at",
            schema: "identity",
            table: "sessions");

        migrationBuilder.DropIndex(
            name: "ix_sessions_unused_created_at",
            schema: "identity",
            table: "sessions");

        migrationBuilder.DropIndex(
            name: "ix_password_reset_tokens_expires_at",
            schema: "identity",
            table: "password_reset_tokens");
    }
}
