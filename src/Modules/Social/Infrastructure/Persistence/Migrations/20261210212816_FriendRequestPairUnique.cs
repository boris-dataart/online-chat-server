using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Social.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261210212816_FriendRequestPairUnique : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "pair_high",
            schema: "social",
            table: "friend_requests",
            type: "uuid",
            nullable: false,
            computedColumnSql: "greatest(from_user_id, to_user_id)",
            stored: true);

        migrationBuilder.AddColumn<Guid>(
            name: "pair_low",
            schema: "social",
            table: "friend_requests",
            type: "uuid",
            nullable: false,
            computedColumnSql: "least(from_user_id, to_user_id)",
            stored: true);

        migrationBuilder.CreateIndex(
            name: "ix_friend_requests_pair_low_pair_high",
            schema: "social",
            table: "friend_requests",
            columns: new[] { "pair_low", "pair_high" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_friend_requests_pair_low_pair_high",
            schema: "social",
            table: "friend_requests");

        migrationBuilder.DropColumn(
            name: "pair_high",
            schema: "social",
            table: "friend_requests");

        migrationBuilder.DropColumn(
            name: "pair_low",
            schema: "social",
            table: "friend_requests");
    }
}
