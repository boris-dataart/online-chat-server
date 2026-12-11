using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Attachments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211170949_AddAttachmentClaim : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "claim_expires_at",
            schema: "attachments",
            table: "attachments",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "claim_token",
            schema: "attachments",
            table: "attachments",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_attachments_claim_token",
            schema: "attachments",
            table: "attachments",
            column: "claim_token",
            filter: "claim_token IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_attachments_claim_token",
            schema: "attachments",
            table: "attachments");

        migrationBuilder.DropColumn(
            name: "claim_expires_at",
            schema: "attachments",
            table: "attachments");

        migrationBuilder.DropColumn(
            name: "claim_token",
            schema: "attachments",
            table: "attachments");
    }
}
