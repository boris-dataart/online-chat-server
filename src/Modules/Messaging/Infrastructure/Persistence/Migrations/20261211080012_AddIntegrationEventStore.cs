using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ChatServer.Modules.Messaging.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211080012_AddIntegrationEventStore : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "inbox_messages",
            schema: "messaging",
            columns: table => new
            {
                event_id = table.Column<Guid>(type: "uuid", nullable: false),
                handler = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_inbox_messages", x => new { x.event_id, x.handler });
            });

        migrationBuilder.CreateTable(
            name: "outbox_messages",
            schema: "messaging",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                seq = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lock_token = table.Column<Guid>(type: "uuid", nullable: true),
                completed_handlers = table.Column<string[]>(type: "text[]", nullable: false),
                processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                dead_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_outbox_messages", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_next_attempt_at",
            schema: "messaging",
            table: "outbox_messages",
            column: "next_attempt_at",
            filter: "processed_at IS NULL AND dead_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_seq",
            schema: "messaging",
            table: "outbox_messages",
            column: "seq",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "inbox_messages",
            schema: "messaging");

        migrationBuilder.DropTable(
            name: "outbox_messages",
            schema: "messaging");
    }
}
