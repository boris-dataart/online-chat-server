using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Rooms.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210215955_RoomUserIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_room_invitations_inviter_id",
            schema: "rooms",
            table: "room_invitations",
            column: "inviter_id");

        migrationBuilder.CreateIndex(
            name: "ix_room_bans_user_id",
            schema: "rooms",
            table: "room_bans",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_room_invitations_inviter_id",
            schema: "rooms",
            table: "room_invitations");

        migrationBuilder.DropIndex(
            name: "ix_room_bans_user_id",
            schema: "rooms",
            table: "room_bans");
    }
}
