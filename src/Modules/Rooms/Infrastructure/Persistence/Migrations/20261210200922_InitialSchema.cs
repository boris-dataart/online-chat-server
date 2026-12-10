using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Rooms.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210200922_InitialSchema : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "rooms");

        migrationBuilder.CreateTable(
            name: "rooms",
            schema: "rooms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                normalized_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                description = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                visibility = table.Column<short>(type: "smallint", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_rooms", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "room_bans",
            schema: "rooms",
            columns: table => new
            {
                room_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                banned_by = table.Column<Guid>(type: "uuid", nullable: false),
                banned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_room_bans", x => new { x.room_id, x.user_id });
                table.ForeignKey(
                    name: "fk_room_bans_rooms_room_id",
                    column: x => x.room_id,
                    principalSchema: "rooms",
                    principalTable: "rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "room_invitations",
            schema: "rooms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                room_id = table.Column<Guid>(type: "uuid", nullable: false),
                invitee_id = table.Column<Guid>(type: "uuid", nullable: false),
                inviter_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_room_invitations", x => x.id);
                table.ForeignKey(
                    name: "fk_room_invitations_rooms_room_id",
                    column: x => x.room_id,
                    principalSchema: "rooms",
                    principalTable: "rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "room_members",
            schema: "rooms",
            columns: table => new
            {
                room_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<short>(type: "smallint", nullable: false),
                joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_room_members", x => new { x.room_id, x.user_id });
                table.CheckConstraint("ck_room_members_role", "role IN (1, 2, 3)");
                table.ForeignKey(
                    name: "fk_room_members_rooms_room_id",
                    column: x => x.room_id,
                    principalSchema: "rooms",
                    principalTable: "rooms",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_room_invitations_invitee_id",
            schema: "rooms",
            table: "room_invitations",
            column: "invitee_id");

        migrationBuilder.CreateIndex(
            name: "ix_room_invitations_room_id_invitee_id",
            schema: "rooms",
            table: "room_invitations",
            columns: new[] { "room_id", "invitee_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_room_members_user_id",
            schema: "rooms",
            table: "room_members",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ux_room_members_single_owner",
            schema: "rooms",
            table: "room_members",
            column: "room_id",
            unique: true,
            filter: "role = 3");

        migrationBuilder.CreateIndex(
            name: "ix_rooms_normalized_name",
            schema: "rooms",
            table: "rooms",
            column: "normalized_name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_rooms_owner_id",
            schema: "rooms",
            table: "rooms",
            column: "owner_id");

        migrationBuilder.CreateIndex(
            name: "ix_rooms_visibility",
            schema: "rooms",
            table: "rooms",
            column: "visibility");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "room_bans",
            schema: "rooms");

        migrationBuilder.DropTable(
            name: "room_invitations",
            schema: "rooms");

        migrationBuilder.DropTable(
            name: "room_members",
            schema: "rooms");

        migrationBuilder.DropTable(
            name: "rooms",
            schema: "rooms");
    }
}
