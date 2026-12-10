using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Attachments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210200926_InitialSchema : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "attachments");

        migrationBuilder.CreateTable(
            name: "attachments",
            schema: "attachments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                message_id = table.Column<long>(type: "bigint", nullable: true),
                uploader_id = table.Column<Guid>(type: "uuid", nullable: false),
                original_file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                content_type = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                storage_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                comment = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attachments", x => x.id);
                table.CheckConstraint("ck_attachments_size_by_kind", "size_bytes >= 0 AND ((kind = 1 AND size_bytes <= 3145728) OR (kind = 2 AND size_bytes <= 20971520))");
            });

        migrationBuilder.CreateIndex(
            name: "ix_attachments_conversation_id",
            schema: "attachments",
            table: "attachments",
            column: "conversation_id");

        migrationBuilder.CreateIndex(
            name: "ix_attachments_message_id",
            schema: "attachments",
            table: "attachments",
            column: "message_id");

        migrationBuilder.CreateIndex(
            name: "ix_attachments_storage_key",
            schema: "attachments",
            table: "attachments",
            column: "storage_key",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "attachments",
            schema: "attachments");
    }
}
