using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Social.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210200920_InitialSchema : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "social");

        migrationBuilder.CreateTable(
            name: "friend_requests",
            schema: "social",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                from_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                to_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_friend_requests", x => x.id);
                table.CheckConstraint("ck_friend_requests_not_self", "from_user_id <> to_user_id");
            });

        migrationBuilder.CreateTable(
            name: "friendships",
            schema: "social",
            columns: table => new
            {
                user_low_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_high_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_friendships", x => new { x.user_low_id, x.user_high_id });
                table.CheckConstraint("ck_friendships_canonical_order", "user_low_id < user_high_id");
            });

        migrationBuilder.CreateTable(
            name: "user_bans",
            schema: "social",
            columns: table => new
            {
                banner_id = table.Column<Guid>(type: "uuid", nullable: false),
                banned_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_bans", x => new { x.banner_id, x.banned_id });
                table.CheckConstraint("ck_user_bans_not_self", "banner_id <> banned_id");
            });

        migrationBuilder.CreateIndex(
            name: "ix_friend_requests_from_user_id_to_user_id",
            schema: "social",
            table: "friend_requests",
            columns: new[] { "from_user_id", "to_user_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_friend_requests_to_user_id",
            schema: "social",
            table: "friend_requests",
            column: "to_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_friendships_user_high_id",
            schema: "social",
            table: "friendships",
            column: "user_high_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_bans_banned_id",
            schema: "social",
            table: "user_bans",
            column: "banned_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "friend_requests",
            schema: "social");

        migrationBuilder.DropTable(
            name: "friendships",
            schema: "social");

        migrationBuilder.DropTable(
            name: "user_bans",
            schema: "social");
    }
}
