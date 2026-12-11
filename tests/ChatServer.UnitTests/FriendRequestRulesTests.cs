using ChatServer.Modules.Social.Domain;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.UnitTests;

/// <summary>INV-40 / INV-41 / INV-42 domain rules for contacts.</summary>
public sealed class FriendRequestRulesTests
{
    private static readonly UserId A = UserId.New();
    private static readonly UserId B = UserId.New();

    private static string? CodeOf<T>(Result<T> r) => r switch
    {
        Ok<T> => null,
        Fail f => f.Error.Code,
    };

    [Fact]
    public void INV40_valid_request_with_optional_text_is_accepted()
    {
        Assert.Null(CodeOf(FriendRequestRules.Validate(A, B, null, PairState.None)));
        Assert.Null(CodeOf(FriendRequestRules.Validate(A, B, "hi there", PairState.None)));
    }

    [Fact]
    public void INV40_cannot_send_request_to_self()
        => Assert.Equal("social.self_request", CodeOf(FriendRequestRules.Validate(A, A, null, PairState.None)));

    [Fact]
    public void INV40_text_limit_is_measured_in_utf8_bytes()
    {
        var chars = Limits.MaxFriendRequestTextLength / 2;
        var exactly = new string('é', chars); // 2 bytes each
        Assert.Null(CodeOf(FriendRequestRules.Validate(A, B, exactly, PairState.None)));
        Assert.Equal("social.text_too_long", CodeOf(FriendRequestRules.Validate(A, B, exactly + "a", PairState.None)));
    }

    [Fact]
    public void INV41_ban_in_either_direction_blocks_contact()
    {
        Assert.True(FriendRequestRules.Validate(A, B, null, PairState.None with { Banned = true }).IsKind<ForbiddenError, Unit>());
    }

    [Fact]
    public void INV40_existing_friendship_or_pending_request_conflicts()
    {
        Assert.Equal("social.already_friends", CodeOf(FriendRequestRules.Validate(A, B, null, PairState.None with { Friends = true })));
        Assert.Equal("social.request_pending", CodeOf(FriendRequestRules.Validate(A, B, null, PairState.None with { PendingOutgoing = true })));
        Assert.Equal("social.request_incoming", CodeOf(FriendRequestRules.Validate(A, B, null, PairState.None with { PendingIncoming = true })));
    }

    [Fact]
    public void INV41_ban_self_is_rejected()
        => Assert.Equal("social.self_ban", CodeOf(FriendRequestRules.ValidateBan(A, A)));

    [Fact]
    public void Canonical_pair_is_order_independent()
        => Assert.Equal(Friendship.Canonical(A.Value, B.Value), Friendship.Canonical(B.Value, A.Value));
}
