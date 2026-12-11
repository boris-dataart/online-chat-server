using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.SignalR.Client;

namespace ChatServer.IntegrationTests;

/// <summary>
/// Issue #20 / ADR-0022: membership, invitation and friend-request changes are pushed to the users they concern, so
/// another tab or a removed member does not wait for the 30 s refetch (INV-68). The pushes only say "refetch this list".
/// </summary>
public sealed class MembershipPushTests(ChatServerFixture fx) : IAsyncLifetime
{
    private static readonly TimeSpan QuietWindow = TimeSpan.FromMilliseconds(600);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly World _w = new(fx);
    private readonly List<Watcher> _watchers = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var watcher in _watchers)
        {
            await watcher.DisposeAsync();
        }
    }

    // --- rooms: membership ----------------------------------------------------------------------

    [Fact]
    public async Task INV68_removing_a_member_pushes_RoomAccessChanged_to_them_and_to_admins_but_not_to_other_members()
    {
        var (owner, admin, kicked, bystander, roomId) = await RoomWithFourAsync();
        var onKicked = await WatchAsync(kicked, "RoomAccessChanged");
        var onKickedOtherTab = await WatchAsync(kicked, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");
        var onAdmin = await WatchAsync(admin, "RoomAccessChanged");
        var onBystander = await WatchAsync(bystander, "RoomAccessChanged");

        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{kicked.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();

        foreach (var watcher in new[] { onKicked, onKickedOtherTab, onOwner, onAdmin })
        {
            Assert.Equal(roomId, (await watcher.NextAsync()).GetProperty("roomId").GetGuid());
        }

        await onBystander.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV68_leaving_a_room_pushes_to_the_leavers_other_tab_and_to_admins()
    {
        var (owner, _, member, bystander, roomId) = await RoomWithFourAsync();
        var otherTab = await WatchAsync(member, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");
        var onBystander = await WatchAsync(bystander, "RoomAccessChanged");

        (await member.Http.PostAsync(new Uri($"/api/rooms/{roomId}/leave", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(roomId, (await otherTab.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());
        await onBystander.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV68_joining_a_public_room_pushes_to_the_joiners_other_tab_and_to_admins()
    {
        var owner = await _w.UserAsync();
        var joiner = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        var otherTab = await WatchAsync(joiner, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");

        (await joiner.Http.PostAsync(new Uri($"/api/rooms/{roomId}/join", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(roomId, (await otherTab.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());
    }

    [Fact]
    public async Task INV68_joining_a_room_one_is_already_in_pushes_nothing()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var onMember = await WatchAsync(member, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");

        (await member.Http.PostAsync(new Uri($"/api/rooms/{roomId}/join", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();

        await onMember.AssertQuietAsync(QuietWindow);
        await onOwner.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV68_granting_and_revoking_admin_pushes_to_the_target_and_to_admins()
    {
        var (owner, _, member, bystander, roomId) = await RoomWithFourAsync();
        var onMember = await WatchAsync(member, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");
        var onBystander = await WatchAsync(bystander, "RoomAccessChanged");

        (await owner.Http.PutAsync(new Uri($"/api/rooms/{roomId}/admins/{member.Id}", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await onMember.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());

        var revoked = await WatchAsync(member, "RoomAccessChanged");
        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/admins/{member.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await revoked.NextAsync()).GetProperty("roomId").GetGuid());
        await onBystander.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV68_lifting_a_room_ban_pushes_to_the_unbanned_user_and_to_admins()
    {
        var (owner, _, kicked, _, roomId) = await RoomWithFourAsync();
        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{kicked.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        var onKicked = await WatchAsync(kicked, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");

        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/bans/{kicked.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();

        Assert.Equal(roomId, (await onKicked.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());
    }

    [Fact]
    public async Task INV68_creating_a_room_pushes_to_the_creators_other_tab()
    {
        var owner = await _w.UserAsync();
        var otherTab = await WatchAsync(owner, "RoomAccessChanged");

        var roomId = await CreateRoomViaApiAsync(owner, "Public");

        Assert.Equal(roomId, (await otherTab.NextAsync()).GetProperty("roomId").GetGuid());
    }

    [Fact]
    public async Task INV68_deleting_a_room_pushes_to_every_member_and_its_invitees()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var invitee = await _w.UserAsync();
        var outsider = await _w.UserAsync();
        var roomId = await CreateRoomViaApiAsync(owner, "Private");
        await _w.AddRoomMemberAsync(roomId, member);
        (await owner.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitee.Id }, Ct)).EnsureSuccessStatusCode();
        var onMember = await WatchAsync(member, "RoomAccessChanged");
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");
        var inviteeInvitations = await WatchAsync(invitee, "InvitationsChanged");
        var onOutsider = await WatchAsync(outsider, "RoomAccessChanged");

        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();

        Assert.Equal(roomId, (await onMember.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await inviteeInvitations.NextAsync()).GetProperty("roomId").GetGuid());
        await onOutsider.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV68_a_refused_change_pushes_nothing()
    {
        var (owner, _, member, bystander, roomId) = await RoomWithFourAsync();
        var onOwner = await WatchAsync(owner, "RoomAccessChanged");
        var onBystander = await WatchAsync(bystander, "RoomAccessChanged");

        using var response = await member.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{bystander.Id}", UriKind.Relative), Ct);

        Assert.False(response.IsSuccessStatusCode);
        await onOwner.AssertQuietAsync(QuietWindow);
        await onBystander.AssertQuietAsync(QuietWindow);
    }

    // --- rooms: invitations ---------------------------------------------------------------------

    [Fact]
    public async Task INV69_inviting_pushes_InvitationsChanged_to_the_invitee_and_to_admins()
    {
        var owner = await _w.UserAsync();
        var invitee = await _w.UserAsync();
        var outsider = await _w.UserAsync();
        var roomId = await CreateRoomViaApiAsync(owner, "Private");
        var onInvitee = await WatchAsync(invitee, "InvitationsChanged");
        var onOwner = await WatchAsync(owner, "InvitationsChanged");
        var onOutsider = await WatchAsync(outsider, "InvitationsChanged");
        var plainMember = await _w.UserAsync();
        await _w.AddRoomMemberAsync(roomId, plainMember);
        var onPlainMember = await WatchAsync(plainMember, "InvitationsChanged");

        (await owner.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitee.Id }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(roomId, (await onInvitee.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());
        await onOutsider.AssertQuietAsync(QuietWindow);
        await onPlainMember.AssertQuietAsync(QuietWindow); // INV-69: pending invitations are for the owner and admins only
    }

    [Fact]
    public async Task INV69_declining_and_accepting_an_invitation_push_to_the_invitee_and_to_admins()
    {
        var owner = await _w.UserAsync();
        var decliner = await _w.UserAsync();
        var joiner = await _w.UserAsync();
        var roomId = await CreateRoomViaApiAsync(owner, "Private");
        foreach (var invitee in new[] { decliner, joiner })
        {
            (await owner.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitee.Id }, Ct)).EnsureSuccessStatusCode();
        }

        var invitationId = (await decliner.Http.GetFromJsonAsync<JsonElement>(new Uri("/api/rooms/invitations", UriKind.Relative), Ct))[0].GetProperty("id").GetGuid();
        var declinerOtherTab = await WatchAsync(decliner, "InvitationsChanged");
        var onOwner = await WatchAsync(owner, "InvitationsChanged");
        (await decliner.Http.DeleteAsync(new Uri($"/api/rooms/invitations/{invitationId}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await declinerOtherTab.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());

        var joinerOtherTab = await WatchAsync(joiner, "InvitationsChanged");
        (await joiner.Http.PostAsync(new Uri($"/api/rooms/{roomId}/join", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await joinerOtherTab.NextAsync()).GetProperty("roomId").GetGuid());
    }

    [Fact]
    public async Task INV69_a_refused_invitation_pushes_nothing()
    {
        var owner = await _w.UserAsync();
        var invitee = await _w.UserAsync();
        var roomId = await CreateRoomViaApiAsync(owner, "Public"); // only private rooms use invitations
        var onInvitee = await WatchAsync(invitee, "InvitationsChanged");

        using var response = await owner.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitee.Id }, Ct);

        Assert.False(response.IsSuccessStatusCode);
        await onInvitee.AssertQuietAsync(QuietWindow);
    }

    // --- social: friend requests ----------------------------------------------------------------

    [Fact]
    public async Task INV41_sending_a_friend_request_pushes_FriendRequestsChanged_to_both_users_only()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        var carol = await _w.UserAsync();
        var onAlice = await WatchAsync(alice, "FriendRequestsChanged");
        var onBob = await WatchAsync(bob, "FriendRequestsChanged");
        var onCarol = await WatchAsync(carol, "FriendRequestsChanged");

        (await alice.Http.PostAsJsonAsync(new Uri("/api/social/friend-requests", UriKind.Relative), new { userId = bob.Id }, Ct)).EnsureSuccessStatusCode();

        await onAlice.NextAsync();
        await onBob.NextAsync();
        await onCarol.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV41_accepting_declining_and_cancelling_a_request_push_to_both_users()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        var carol = await _w.UserAsync();
        var dave = await _w.UserAsync();
        var toBob = await SendRequestAsync(alice, bob);
        var toCarol = await SendRequestAsync(alice, carol);
        var toDave = await SendRequestAsync(alice, dave);

        var onAlice = await WatchAsync(alice, "FriendRequestsChanged");
        var onBob = await WatchAsync(bob, "FriendRequestsChanged");
        (await bob.Http.PostAsync(new Uri($"/api/social/friend-requests/{toBob}/accept", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        await onAlice.NextAsync();
        await onBob.NextAsync();

        var onCarol = await WatchAsync(carol, "FriendRequestsChanged");
        var aliceAfterDecline = await WatchAsync(alice, "FriendRequestsChanged");
        (await carol.Http.PostAsync(new Uri($"/api/social/friend-requests/{toCarol}/decline", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        await onCarol.NextAsync();
        await aliceAfterDecline.NextAsync();

        var onDave = await WatchAsync(dave, "FriendRequestsChanged");
        var aliceAfterCancel = await WatchAsync(alice, "FriendRequestsChanged");
        (await alice.Http.DeleteAsync(new Uri($"/api/social/friend-requests/{toDave}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        await onDave.NextAsync();
        await aliceAfterCancel.NextAsync();
    }

    [Fact]
    public async Task INV41_removing_a_friend_and_banning_and_unbanning_push_to_the_users_concerned()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        var carol = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        await _w.BefriendAsync(alice, carol);

        var onAlice = await WatchAsync(alice, "FriendRequestsChanged");
        var onBob = await WatchAsync(bob, "FriendRequestsChanged");
        (await alice.Http.DeleteAsync(new Uri($"/api/social/friends/{bob.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        await onAlice.NextAsync();
        await onBob.NextAsync();

        var aliceAfterBan = await WatchAsync(alice, "FriendRequestsChanged");
        var onCarol = await WatchAsync(carol, "FriendRequestsChanged");
        (await alice.Http.PostAsJsonAsync(new Uri("/api/social/bans", UriKind.Relative), new { userId = carol.Id }, Ct)).EnsureSuccessStatusCode();
        await aliceAfterBan.NextAsync();
        await onCarol.NextAsync(); // the ban ended a friendship, so carol's friends list changed too

        var aliceAfterUnban = await WatchAsync(alice, "FriendRequestsChanged");
        var carolAfterUnban = await WatchAsync(carol, "FriendRequestsChanged");
        (await alice.Http.DeleteAsync(new Uri($"/api/social/bans/{carol.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        await aliceAfterUnban.NextAsync();
        await carolAfterUnban.AssertQuietAsync(QuietWindow); // an unban restores nothing for the other user (ADR-0029 §2)
    }

    [Fact]
    public async Task INV41_banning_a_stranger_pushes_to_the_banner_only()
    {
        var banner = await _w.UserAsync();
        var stranger = await _w.UserAsync();
        var onBanner = await WatchAsync(banner, "FriendRequestsChanged");
        var onStranger = await WatchAsync(stranger, "FriendRequestsChanged");

        (await banner.Http.PostAsJsonAsync(new Uri("/api/social/bans", UriKind.Relative), new { userId = stranger.Id }, Ct)).EnsureSuccessStatusCode();

        await onBanner.NextAsync();
        await onStranger.AssertQuietAsync(QuietWindow); // a bare ban must not tell the banned user who banned them or when
    }

    [Fact]
    public async Task INV41_banning_a_user_who_sent_a_request_pushes_to_both_users()
    {
        var banner = await _w.UserAsync();
        var sender = await _w.UserAsync();
        await SendRequestAsync(sender, banner);
        var onBanner = await WatchAsync(banner, "FriendRequestsChanged");
        var onSender = await WatchAsync(sender, "FriendRequestsChanged");

        (await banner.Http.PostAsJsonAsync(new Uri("/api/social/bans", UriKind.Relative), new { userId = sender.Id }, Ct)).EnsureSuccessStatusCode();

        await onBanner.NextAsync();
        await onSender.NextAsync(); // their outgoing request vanished, which they can see anyway
    }

    [Fact]
    public async Task INV69_removing_an_invited_user_and_the_inviter_withdrawing_push_InvitationsChanged()
    {
        var owner = await _w.UserAsync();
        var invitedA = await _w.UserAsync();
        var invitedB = await _w.UserAsync();
        var bystander = await _w.UserAsync();
        var roomId = await CreateRoomViaApiAsync(owner, "Private");
        foreach (var invitee in new[] { invitedA, invitedB })
        {
            (await owner.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitee.Id }, Ct)).EnsureSuccessStatusCode();
        }

        await _w.AddRoomMemberAsync(roomId, invitedA); // a member who still has a pending invitation row: removing them drops it
        var onBystander = await WatchAsync(bystander, "InvitationsChanged");
        var onA = await WatchAsync(invitedA, "InvitationsChanged");
        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{invitedA.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await onA.NextAsync()).GetProperty("roomId").GetGuid());

        var invitationB = (await invitedB.Http.GetFromJsonAsync<JsonElement>(new Uri("/api/rooms/invitations", UriKind.Relative), Ct))[0].GetProperty("id").GetGuid();
        var onB = await WatchAsync(invitedB, "InvitationsChanged");
        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/invitations/{invitationB}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await onB.NextAsync()).GetProperty("roomId").GetGuid());
        await onBystander.AssertQuietAsync(QuietWindow);
    }

    [Fact]
    public async Task INV69_an_inviter_who_leaves_or_is_removed_pushes_InvitationsChanged_to_their_invitees_and_the_admins_only()
    {
        var owner = await _w.UserAsync();
        var leaver = await _w.UserAsync();
        var removed = await _w.UserAsync();
        var plainMember = await _w.UserAsync();
        var invitedByLeaver = await _w.UserAsync();
        var invitedByRemoved = await _w.UserAsync();
        var invitedByOwner = await _w.UserAsync();
        var bystander = await _w.UserAsync();
        var roomId = await CreateRoomViaApiAsync(owner, "Private");
        await _w.AddRoomMemberAsync(roomId, leaver);
        await _w.AddRoomMemberAsync(roomId, removed);
        await _w.AddRoomMemberAsync(roomId, plainMember);
        (await leaver.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitedByLeaver.Id }, Ct)).EnsureSuccessStatusCode();
        (await removed.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitedByRemoved.Id }, Ct)).EnsureSuccessStatusCode();
        (await owner.Http.PostAsJsonAsync(new Uri($"/api/rooms/{roomId}/invitations", UriKind.Relative), new { userId = invitedByOwner.Id }, Ct)).EnsureSuccessStatusCode();
        var quiet = new[]
        {
            await WatchAsync(bystander, "InvitationsChanged"),
            await WatchAsync(plainMember, "InvitationsChanged"),
            await WatchAsync(invitedByOwner, "InvitationsChanged"), // their invitation is untouched
        };
        var onOwner = await WatchAsync(owner, "InvitationsChanged");

        var onLeaverInvitee = await WatchAsync(invitedByLeaver, "InvitationsChanged");
        (await leaver.Http.PostAsync(new Uri($"/api/rooms/{roomId}/leave", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await onLeaverInvitee.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());

        var onRemovedInvitee = await WatchAsync(invitedByRemoved, "InvitationsChanged");
        (await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{removed.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(roomId, (await onRemovedInvitee.NextAsync()).GetProperty("roomId").GetGuid());
        Assert.Equal(roomId, (await onOwner.NextAsync()).GetProperty("roomId").GetGuid());
        foreach (var watcher in quiet)
        {
            await watcher.AssertQuietAsync(QuietWindow);
        }
    }

    [Fact]
    public async Task INV41_a_refused_friend_request_pushes_nothing()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await SendRequestAsync(alice, bob);
        var onAlice = await WatchAsync(alice, "FriendRequestsChanged");
        var onBob = await WatchAsync(bob, "FriendRequestsChanged");

        using var duplicate = await alice.Http.PostAsJsonAsync(new Uri("/api/social/friend-requests", UriKind.Relative), new { userId = bob.Id }, Ct);

        Assert.False(duplicate.IsSuccessStatusCode);
        await onAlice.AssertQuietAsync(QuietWindow);
        await onBob.AssertQuietAsync(QuietWindow);
    }

    // --- helpers --------------------------------------------------------------------------------

    private async Task<(TestUser Owner, TestUser Admin, TestUser Member, TestUser Bystander, Guid RoomId)> RoomWithFourAsync()
    {
        var owner = await _w.UserAsync();
        var admin = await _w.UserAsync();
        var member = await _w.UserAsync();
        var bystander = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, admin, 2);
        await _w.AddRoomMemberAsync(roomId, member);
        await _w.AddRoomMemberAsync(roomId, bystander);
        return (owner, admin, member, bystander, roomId);
    }

    private static async Task<Guid> CreateRoomViaApiAsync(TestUser owner, string visibility)
    {
        using var response = await owner.Http.PostAsJsonAsync(
            new Uri("/api/rooms", UriKind.Relative), new { name = "push-" + Guid.NewGuid().ToString("N")[..12], description = "", visibility }, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SendRequestAsync(TestUser from, TestUser to)
    {
        (await from.Http.PostAsJsonAsync(new Uri("/api/social/friend-requests", UriKind.Relative), new { userId = to.Id }, Ct)).EnsureSuccessStatusCode();
        var view = await to.Http.GetFromJsonAsync<JsonElement>(new Uri("/api/social/friend-requests", UriKind.Relative), Ct);
        return view.GetProperty("incoming").EnumerateArray().Single(r => r.GetProperty("fromUserId").GetGuid() == from.Id).GetProperty("id").GetGuid();
    }

    private async Task<Watcher> WatchAsync(TestUser user, string eventName)
    {
        var watcher = new Watcher(_w.Connect(user), eventName);
        _watchers.Add(watcher);
        await watcher.StartAsync();
        return watcher;
    }

    /// <summary>One hub connection that records every payload of one event, so a test can wait for one or prove there is none.</summary>
    private sealed class Watcher : IAsyncDisposable
    {
        private readonly HubConnection _connection;
        private readonly ConcurrentQueue<JsonElement> _received = new();

        public Watcher(HubConnection connection, string eventName)
        {
            _connection = connection;
            _connection.On<JsonElement>(eventName, payload => _received.Enqueue(payload));
        }

        public Task StartAsync() => _connection.StartAsync(Ct);

        public async Task<JsonElement> NextAsync()
        {
            var until = DateTime.UtcNow + Limits.MessageDeliveryBudget;
            JsonElement payload;
            while (!_received.TryDequeue(out payload))
            {
                Assert.True(DateTime.UtcNow < until, $"Nothing received within {Limits.MessageDeliveryBudget.TotalSeconds:0.#} s.");
                await Task.Delay(20, Ct);
            }

            return payload;
        }

        public async Task AssertQuietAsync(TimeSpan window)
        {
            await Task.Delay(window, Ct);
            Assert.True(_received.IsEmpty, "A push arrived that should not have.");
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }
}
