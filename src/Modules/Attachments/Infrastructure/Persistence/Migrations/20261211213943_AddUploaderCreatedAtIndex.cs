using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Attachments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211213943_AddUploaderCreatedAtIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_attachments_uploader_id_created_at",
            schema: "attachments",
            table: "attachments",
            columns: new[] { "uploader_id", "created_at" })
            .Annotation("Npgsql:IndexInclude", new[] { "size_bytes" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_attachments_uploader_id_created_at",
            schema: "attachments",
            table: "attachments");
    }
}
