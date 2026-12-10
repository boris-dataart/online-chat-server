using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Rooms.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210213713_RoomVisibilityCheck : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddCheckConstraint(
            name: "ck_rooms_visibility",
            schema: "rooms",
            table: "rooms",
            sql: "visibility IN (1, 2)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_rooms_visibility",
            schema: "rooms",
            table: "rooms");
    }
}
