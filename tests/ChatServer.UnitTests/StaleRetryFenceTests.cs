using System.Text.Json.Nodes;
using ChatServer.Host.Realtime;
using ChatServer.Modules.Rooms.Domain;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;

namespace ChatServer.UnitTests;

/// <summary>ADR-0040: the version comparisons behind the stale-retry guards of outbox handlers.</summary>
public sealed class StaleRetryFenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    // ---- UserBanned: which invitations a delivery may withdraw ----------------------------------

    [Fact]
    public void INV41_a_ban_that_no_longer_stands_withdraws_only_what_was_pending_at_ban_time()
        => Assert.Equal(T0, BanInvitationCutoff.Of(banOccurredAt: T0, checkedAt: T0.AddMinutes(5), banStands: false));

    [Fact]
    public void INV41_a_ban_that_stands_also_withdraws_invitations_that_slipped_in_up_to_the_check()
        => Assert.Equal(T0.AddMinutes(5), BanInvitationCutoff.Of(T0, T0.AddMinutes(5), banStands: true));

    [Fact]
    public void INV41_the_cutoff_never_moves_before_the_ban_even_if_the_clock_reads_earlier()
        => Assert.Equal(T0, BanInvitationCutoff.Of(T0, T0.AddSeconds(-1), banStands: true));

    [Fact]
    public void INV41_an_event_without_a_version_that_no_longer_stands_withdraws_nothing()
        => Assert.Null(BanInvitationCutoff.Of(default, T0, banStands: false));

    [Fact]
    public void INV41_an_event_without_a_version_that_stands_is_bounded_by_the_check()
        => Assert.Equal(T0, BanInvitationCutoff.Of(default, T0, banStands: true));

    // ---- RoomMemberRemoved: which subscriptions a removal covers --------------------------------

    [Theory]
    [InlineData(-1, 0, true)] // granted under an older membership than the one that ended
    [InlineData(0, 0, true)] // the same membership
    [InlineData(1, 0, false)] // granted under a later membership: the member is back
    public void INV68_a_removal_covers_only_subscriptions_granted_up_to_the_ended_membership(int granted, int ended, bool covered)
        => Assert.Equal(covered, ConversationSubscriptions.IsCoveredBy(T0.AddHours(granted), T0.AddHours(ended)));

    [Fact]
    public void INV68_an_unknown_version_on_either_side_is_covered_so_the_guard_fails_closed()
    {
        Assert.True(ConversationSubscriptions.IsCoveredBy(null, T0));
        Assert.True(ConversationSubscriptions.IsCoveredBy(T0, null));
        Assert.True(ConversationSubscriptions.IsCoveredBy(null, null));
    }

    [Fact]
    public void INV68_a_removal_selects_only_the_subscriptions_it_covers()
    {
        var subs = new ConversationSubscriptions();
        var (user, other, conversation) = (UserId.New(), UserId.New(), ConversationId.New());
        subs.Add("old-tab", user, conversation, T0);
        subs.Add("new-tab", user, conversation, T0.AddHours(1));
        subs.Add("someone-else", other, conversation, T0);

        Assert.Equal(["old-tab"], subs.ConnectionsOf(user, conversation, endedVersion: T0));
        Assert.Equal(["new-tab", "old-tab"], subs.ConnectionsOf(user, conversation).Order());
        Assert.True(subs.IsCovered("old-tab", conversation, T0));
        Assert.False(subs.IsCovered("new-tab", conversation, T0)); // newer: the removal leaves it alone
        Assert.Equal(["someone-else"], subs.ConnectionsOf(other, conversation));
    }

    [Fact]
    public void INV68_a_tab_that_rejoins_after_it_was_selected_is_no_longer_covered()
    {
        var subs = new ConversationSubscriptions();
        var (user, conversation) = (UserId.New(), ConversationId.New());
        subs.Add("tab", user, conversation, T0);
        Assert.Equal(["tab"], subs.ConnectionsOf(user, conversation, endedVersion: T0));

        subs.Add("tab", user, conversation, T0.AddHours(1)); // the join re-validated it under the later membership

        Assert.False(subs.IsCovered("tab", conversation, T0)); // so the removal, which decides again under the tab's lock, skips it
    }

    [Fact]
    public void INV68_a_forgotten_or_unknown_tab_is_never_covered_and_no_version_covers_every_tracked_tab()
    {
        var subs = new ConversationSubscriptions();
        var (user, conversation) = (UserId.New(), ConversationId.New());
        subs.Add("tab", user, conversation, T0.AddYears(1));

        Assert.True(subs.IsCovered("tab", conversation, endedVersion: null));
        subs.Remove("tab", conversation);
        Assert.False(subs.IsCovered("tab", conversation, endedVersion: null)); // already gone: a later removal adds or drops nothing
        Assert.False(subs.IsCovered("nobody", conversation, T0));
    }

    [Fact]
    public async Task INV68_the_tab_lock_serialises_changes_to_one_connection_only()
    {
        var subs = new ConversationSubscriptions();
        using var held = await subs.LockAsync("tab", UserId.New(), Ct);

        var same = subs.LockAsync("tab", UserId.New(), Ct);
        using var other = await subs.LockAsync("other-tab", UserId.New(), Ct); // another connection is not held up
        Assert.False(same.IsCompleted);

        held.Dispose();
        using var acquired = await same;
    }

    [Fact]
    public async Task INV68_only_a_join_creates_a_tab_entry_and_a_disconnect_removes_it_with_its_lock()
    {
        var subs = new ConversationSubscriptions();
        Assert.Null(await subs.TryLockAsync("tab", Ct)); // a removal or an undo never creates an entry
        Assert.False(subs.IsTracked("tab"));

        using (await subs.LockAsync("tab", UserId.New(), Ct)) // a join does
        {
            Assert.True(subs.IsTracked("tab"));
        }

        using (await subs.TryLockAsync("tab", Ct) ?? throw new InvalidOperationException("tracked"))
        {
        }

        subs.RemoveConnection("tab");

        Assert.False(subs.IsTracked("tab")); // entry and lock are one thing: nothing is left to grow
        Assert.Null(await subs.TryLockAsync("tab", Ct));
        Assert.False(subs.IsTracked("tab"));
    }

    // ---- stored payloads --------------------------------------------------------------------------

    [Fact]
    public void INV95_a_RoomMemberRemoved_row_written_before_the_version_existed_is_still_readable()
    {
        var (room, user) = (RoomId.New(), UserId.New());
        var current = new RoomMemberRemoved(room, user, RemovedBy: null, Banned: false, T0) { OccurredAt = T0 };
        var node = JsonNode.Parse(DurableEventRegistry.Serialize(current))!.AsObject();
        Assert.True(node.Remove("membershipVersion")); // exactly what an older Host stored
        var legacy = node.ToJsonString();

        var read = (RoomMemberRemoved)DurableEventRegistry.Deserialize(typeof(RoomMemberRemoved), legacy)!;

        Assert.Null(read.MembershipVersion); // the handler then applies the change as it always did
        Assert.Equal(room, read.RoomId);
        Assert.Equal(user, read.UserId);
    }

    [Fact]
    public void INV95_a_RoomMemberRemoved_version_survives_the_stored_json()
    {
        var e = new RoomMemberRemoved(RoomId.New(), UserId.New(), RemovedBy: null, Banned: true, MembershipVersion: T0) { OccurredAt = T0.AddMinutes(1) };

        var copy = (RoomMemberRemoved)DurableEventRegistry.Deserialize(typeof(RoomMemberRemoved), DurableEventRegistry.Serialize(e))!;

        Assert.Equal(e, copy);
        Assert.Equal(T0, copy.MembershipVersion);
    }
}
