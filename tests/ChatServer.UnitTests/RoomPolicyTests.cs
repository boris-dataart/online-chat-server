using ChatServer.Modules.Rooms.Domain;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.UnitTests;

/// <summary>Domain rules for rooms: INV-02, INV-52, INV-60..INV-67.</summary>
public sealed class RoomPolicyTests
{
    private static string? CodeOf<T>(Result<T> r) => r switch
    {
        Ok<T> => null,
        Fail f => f.Error.Code,
    };

    // ---- names (INV-60) ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void INV60_room_name_is_required(string? name)
        => Assert.Equal("rooms.name_required", CodeOf(RoomName.Create(name)));

    [Fact]
    public void INV60_room_name_over_limit_is_rejected_and_exact_limit_accepted()
    {
        Assert.Null(CodeOf(RoomName.Create(new string('a', Limits.MaxRoomNameLength))));
        Assert.Equal("rooms.name_too_long", CodeOf(RoomName.Create(new string('a', Limits.MaxRoomNameLength + 1))));
    }

    [Fact]
    public void INV60_room_name_is_trimmed_and_normalized_case_insensitively()
    {
        var a = RoomName.Create("  Team-Chat ").Success();
        var b = RoomName.Create("team-chat").Success();

        Assert.Equal("Team-Chat", a.Display);
        Assert.Equal(a.Normalized, b.Normalized);
    }

    // ---- joining (INV-02, INV-66, INV-67) ----

    [Fact]
    public void INV02_join_allowed_at_999_rejected_at_1000()
    {
        Assert.Null(CodeOf(RoomPolicy.CanJoin(RoomVisibility.Public, false, false, Limits.MaxRoomParticipants - 1)));
        Assert.Equal("rooms.full", CodeOf(RoomPolicy.CanJoin(RoomVisibility.Public, false, false, Limits.MaxRoomParticipants)));
    }

    [Fact]
    public void INV66_banned_user_cannot_join_public_room()
        => Assert.Equal("rooms.banned", CodeOf(RoomPolicy.CanJoin(RoomVisibility.Public, true, false, 1)));

    [Fact]
    public void INV66_ban_outranks_invitation_and_does_not_leak_private_room()
    {
        Assert.True(RoomPolicy.CanJoin(RoomVisibility.Private, true, true, 1).IsKind<NotFoundError, Unit>());
    }

    [Fact]
    public void INV67_private_room_requires_invitation()
    {
        Assert.True(RoomPolicy.CanJoin(RoomVisibility.Private, false, false, 1).IsKind<NotFoundError, Unit>());
        Assert.Null(CodeOf(RoomPolicy.CanJoin(RoomVisibility.Private, false, true, 1)));
    }

    [Fact]
    public void INV52_INV67_unknown_visibility_is_treated_as_private()
        => Assert.True(RoomPolicy.CanJoin((RoomVisibility)99, false, false, 1).IsKind<NotFoundError, Unit>());

    [Theory]
    [InlineData("bad\u200Bname")]
    [InlineData("zero\u200Dwidth")]
    [InlineData("tab\there")]
    [InlineData("new\nline")]
    public void INV60_room_name_rejects_control_and_zero_width_characters(string name)
        => Assert.Equal("rooms.name_invalid", CodeOf(RoomName.Create(name)));

    // ---- leaving (INV-63) ----

    [Fact]
    public void INV63_owner_cannot_leave()
    {
        Assert.True(RoomPolicy.CanLeave(RoomRole.Owner).IsKind<ConflictError, Unit>());
    }

    [Theory]
    [InlineData(RoomRole.Member)]
    [InlineData(RoomRole.Admin)]
    public void Member_and_admin_can_leave(RoomRole role) => Assert.Null(CodeOf(RoomPolicy.CanLeave(role)));

    [Fact]
    public void INV52_non_member_cannot_leave()
        => Assert.True(RoomPolicy.CanLeave(RoomRole.None).IsKind<NotFoundError, Unit>());

    // ---- moderation matrix (INV-62, INV-64) ----

    public static TheoryData<RoomRole, RoomRole, bool> RemoveMatrix => new()
    {
        { RoomRole.Owner, RoomRole.Admin, true },
        { RoomRole.Owner, RoomRole.Member, true },
        { RoomRole.Owner, RoomRole.Owner, false },
        { RoomRole.Admin, RoomRole.Member, true },
        { RoomRole.Admin, RoomRole.Admin, false },
        { RoomRole.Admin, RoomRole.Owner, false },
        { RoomRole.Member, RoomRole.Member, false },
        { RoomRole.Member, RoomRole.Admin, false },
        { RoomRole.Member, RoomRole.Owner, false },
        { RoomRole.None, RoomRole.Member, false },
        { RoomRole.Owner, RoomRole.None, false },
        { (RoomRole)99, RoomRole.Member, false },
        { RoomRole.Owner, (RoomRole)99, false },
    };

    [Theory]
    [MemberData(nameof(RemoveMatrix))]
    public void INV64_INV62_remove_matrix(RoomRole actor, RoomRole target, bool allowed)
        => Assert.Equal(allowed, CodeOf(RoomPolicy.CanRemove(actor, target)) is null);

    public static TheoryData<RoomRole, RoomRole, bool> GrantMatrix => new()
    {
        { RoomRole.Owner, RoomRole.Member, true },
        { RoomRole.Admin, RoomRole.Member, true },
        { RoomRole.Member, RoomRole.Member, false },
        { RoomRole.Owner, RoomRole.Admin, false },
        { RoomRole.Owner, RoomRole.Owner, false },
        { RoomRole.None, RoomRole.Member, false },
        { RoomRole.Owner, RoomRole.None, false },
    };

    [Theory]
    [MemberData(nameof(GrantMatrix))]
    public void INV64_grant_admin_matrix(RoomRole actor, RoomRole target, bool allowed)
        => Assert.Equal(allowed, CodeOf(RoomPolicy.CanGrantAdmin(actor, target)) is null);

    public static TheoryData<RoomRole, RoomRole, bool> RevokeMatrix => new()
    {
        { RoomRole.Owner, RoomRole.Admin, true },
        { RoomRole.Admin, RoomRole.Admin, true },
        { RoomRole.Admin, RoomRole.Owner, false },
        { RoomRole.Owner, RoomRole.Owner, false },
        { RoomRole.Member, RoomRole.Admin, false },
        { RoomRole.Owner, RoomRole.Member, false },
        { RoomRole.None, RoomRole.Admin, false },
    };

    [Theory]
    [MemberData(nameof(RevokeMatrix))]
    public void INV62_INV64_revoke_admin_matrix_never_touches_owner(RoomRole actor, RoomRole target, bool allowed)
        => Assert.Equal(allowed, CodeOf(RoomPolicy.CanRevokeAdmin(actor, target)) is null);

    [Theory]
    [InlineData(RoomRole.Owner, true)]
    [InlineData(RoomRole.Admin, false)]
    [InlineData(RoomRole.Member, false)]
    [InlineData(RoomRole.None, false)]
    [InlineData((RoomRole)99, false)]
    public void INV64_only_owner_deletes_room(RoomRole actor, bool allowed)
        => Assert.Equal(allowed, CodeOf(RoomPolicy.CanDelete(actor)) is null);

    [Theory]
    [InlineData(RoomRole.Owner, true)]
    [InlineData(RoomRole.Admin, true)]
    [InlineData(RoomRole.Member, false)]
    [InlineData(RoomRole.None, false)]
    [InlineData((RoomRole)99, false)]
    public void INV52_INV64_moderation_requires_admin_and_unknown_denies(RoomRole actor, bool allowed)
        => Assert.Equal(allowed, CodeOf(RoomPolicy.CanModerate(actor)) is null);
}
