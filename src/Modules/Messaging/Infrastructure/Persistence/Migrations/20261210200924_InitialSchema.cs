using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ChatServer.Modules.Messaging.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210200924_InitialSchema : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "messaging");

        migrationBuilder.CreateTable(
            name: "conversations",
            schema: "messaging",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                room_id = table.Column<Guid>(type: "uuid", nullable: true),
                direct_user_low_id = table.Column<Guid>(type: "uuid", nullable: true),
                direct_user_high_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_conversations", x => x.id);
                table.CheckConstraint("ck_conversations_shape", "(kind = 1 AND room_id IS NOT NULL AND direct_user_low_id IS NULL AND direct_user_high_id IS NULL) OR (kind = 2 AND room_id IS NULL AND direct_user_low_id IS NOT NULL AND direct_user_high_id IS NOT NULL AND direct_user_low_id < direct_user_high_id)");
            });

        migrationBuilder.CreateTable(
            name: "messages",
            schema: "messaging",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                text = table.Column<string>(type: "text", nullable: true),
                reply_to_id = table.Column<long>(type: "bigint", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                edited_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_messages", x => x.id);
                table.CheckConstraint("ck_messages_text_max_bytes", "text IS NULL OR octet_length(text) <= 3072");
                table.ForeignKey(
                    name: "fk_messages_conversations_conversation_id",
                    column: x => x.conversation_id,
                    principalSchema: "messaging",
                    principalTable: "conversations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_messages_messages_reply_to_id",
                    column: x => x.reply_to_id,
                    principalSchema: "messaging",
                    principalTable: "messages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "read_markers",
            schema: "messaging",
            columns: table => new
            {
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                last_read_message_id = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_read_markers", x => new { x.conversation_id, x.user_id });
                table.ForeignKey(
                    name: "fk_read_markers_conversations_conversation_id",
                    column: x => x.conversation_id,
                    principalSchema: "messaging",
                    principalTable: "conversations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_conversations_direct_user_high_id",
            schema: "messaging",
            table: "conversations",
            column: "direct_user_high_id");

        migrationBuilder.CreateIndex(
            name: "ix_conversations_direct_user_low_id_direct_user_high_id",
            schema: "messaging",
            table: "conversations",
            columns: new[] { "direct_user_low_id", "direct_user_high_id" },
            unique: true,
            filter: "kind = 2");

        migrationBuilder.CreateIndex(
            name: "ix_conversations_room_id",
            schema: "messaging",
            table: "conversations",
            column: "room_id",
            unique: true,
            filter: "room_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_messages_conversation_id_id",
            schema: "messaging",
            table: "messages",
            columns: new[] { "conversation_id", "id" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_messages_reply_to_id",
            schema: "messaging",
            table: "messages",
            column: "reply_to_id");

        migrationBuilder.CreateIndex(
            name: "ix_read_markers_user_id",
            schema: "messaging",
            table: "read_markers",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "messages",
            schema: "messaging");

        migrationBuilder.DropTable(
            name: "read_markers",
            schema: "messaging");

        migrationBuilder.DropTable(
            name: "conversations",
            schema: "messaging");
    }
}
