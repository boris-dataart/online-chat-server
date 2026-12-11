using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatServer.Modules.Rooms.Infrastructure.Persistence.Migrations;

/// <summary>
/// ADR-0036: an invitation stands only while its inviter is a member. Invitations sent by someone who had already left or
/// been removed before that rule existed are withdrawn once here; from now on leaving and removal withdraw them as they
/// happen. A ban outranks a stale membership row (INV-66), so a banned inviter counts as gone too.
/// </summary>
public partial class _20261211204228_WithdrawInvitationsOfFormerMembers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(WithdrawSql);

    /// <summary>The data fix, kept apart so a test can run it against real rows.</summary>
    internal const string WithdrawSql = """
        DELETE FROM rooms.room_invitations i
        WHERE NOT EXISTS (SELECT 1 FROM rooms.room_members m WHERE m.room_id = i.room_id AND m.user_id = i.inviter_id)
           OR EXISTS (SELECT 1 FROM rooms.room_bans b WHERE b.room_id = i.room_id AND b.user_id = i.inviter_id);
        """;

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Withdrawn invitations are not restored: they were invalid under the rule this migration applies.
    }
}
