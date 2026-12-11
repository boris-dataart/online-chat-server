using System.Net;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using static ChatServer.IntegrationTests.SocialRoomsHost;

namespace ChatServer.IntegrationTests;

/// <summary>INV-40..INV-42: friend requests, friendships and user-to-user bans over HTTP.</summary>
public sealed class SocialTests(ChatServerFixture fx)
{
    private readonly SocialRoomsHost _host = new(fx);

    private async Task<(SeededUser A, SeededUser B)> FriendsAsync()
    {
        var a = await _host.NewUserAsync();
        var b = await _host.NewUserAsync();
        var sent = await JsonAsync(await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username, message = "hi" }));
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, $"/api/social/friend-requests/{sent.GetProperty("id").GetGuid()}/accept"));
        return (a, b);
    }

    [Fact]
    public async Task INV04_friends_list_uses_the_same_presence_names_as_the_push()
    {
        var (a, b) = await FriendsAsync();
        using var _a = a;
        using var _b = b;

        async Task<string?> PresenceOfBAsync()
            => (await JsonAsync(await GetAsync(a.Client, "/api/social/friends")))[0].GetProperty("presence").GetString();

        Assert.Equal("offline", await PresenceOfBAsync());
        var tracker = Factory.Services.GetRequiredService<IPresenceTracker>(); // the host these clients talk to
        tracker.TabConnected(b.Id, "conn-" + Guid.NewGuid());
        Assert.Equal("online", await PresenceOfBAsync());
    }

    [Fact]
    public async Task INV40_friendship_exists_only_after_recipient_accepts()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();

        var send = await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username, message = "let's chat" });
        AssertStatus(HttpStatusCode.Created, send);
        var requestId = (await JsonAsync(send)).GetProperty("id").GetGuid();

        // Pending: nobody is a friend yet, personal messaging is not allowed.
        Assert.Equal(0, (await JsonAsync(await GetAsync(a.Client, "/api/social/friends"))).GetArrayLength());
        Assert.Equal(DirectChatState.NotFriends, await DirectStateAsync(a.Id, b.Id));

        var incoming = await JsonAsync(await GetAsync(b.Client, "/api/social/friend-requests"));
        Assert.Equal("let's chat", incoming.GetProperty("incoming")[0].GetProperty("message").GetString());

        // The sender cannot confirm their own request.
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(a.Client, $"/api/social/friend-requests/{requestId}/accept"));
        Assert.Equal(DirectChatState.NotFriends, await DirectStateAsync(a.Id, b.Id));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, $"/api/social/friend-requests/{requestId}/accept"));

        Assert.Equal(DirectChatState.Active, await DirectStateAsync(a.Id, b.Id));
        var friendsOfA = await JsonAsync(await GetAsync(a.Client, "/api/social/friends"));
        Assert.Equal(b.Username, friendsOfA[0].GetProperty("username").GetString());
        var friendsOfB = await JsonAsync(await GetAsync(b.Client, "/api/social/friends"));
        Assert.Equal(a.Username, friendsOfB[0].GetProperty("username").GetString());
    }

    [Fact]
    public async Task INV40_request_can_be_declined_or_cancelled_without_creating_a_friendship()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        using var c = await _host.NewUserAsync();

        var toB = (await JsonAsync(await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }))).GetProperty("id").GetGuid();
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, $"/api/social/friend-requests/{toB}/decline"));

        var toC = (await JsonAsync(await PostAsync(a.Client, "/api/social/friend-requests", new { userId = c.Id.Value }))).GetProperty("id").GetGuid();
        AssertStatus(HttpStatusCode.NotFound, await DeleteAsync(c.Client, $"/api/social/friend-requests/{toC}")); // only the sender cancels
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(a.Client, $"/api/social/friend-requests/{toC}"));

        Assert.Equal(DirectChatState.NotFriends, await DirectStateAsync(a.Id, b.Id));
        Assert.Equal(DirectChatState.NotFriends, await DirectStateAsync(a.Id, c.Id));
        // After a decline the sender may try again.
        AssertStatus(HttpStatusCode.Created, await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }));
    }

    [Fact]
    public async Task INV40_invalid_and_conflicting_requests_are_rejected()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();

        var self = await PostAsync(a.Client, "/api/social/friend-requests", new { username = a.Username });
        AssertStatus(HttpStatusCode.BadRequest, self);
        Assert.Equal("social.self_request", await ProblemCodeAsync(self));
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(a.Client, "/api/social/friend-requests", new { username = "nobody-" + Guid.NewGuid().ToString("N")[..10] }));
        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username, message = new string('x', 501) }));
        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(a.Client, "/api/social/friend-requests", new { }));

        AssertStatus(HttpStatusCode.Created, await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }));
        var duplicate = await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username });
        AssertStatus(HttpStatusCode.Conflict, duplicate);
        Assert.Equal("social.request_pending", await ProblemCodeAsync(duplicate));

        var reverse = await PostAsync(b.Client, "/api/social/friend-requests", new { username = a.Username });
        AssertStatus(HttpStatusCode.Conflict, reverse);
        Assert.Equal("social.request_incoming", await ProblemCodeAsync(reverse));
    }

    [Fact]
    public async Task INV40_requests_require_a_session()
    {
        using var anonymous = fx.Factory.CreateClient();
        AssertStatus(HttpStatusCode.Unauthorized, await GetAsync(anonymous, "/api/social/friends"));
    }

    [Fact]
    public async Task INV41_ban_ends_friendship_blocks_contact_and_publishes_UserBanned()
    {
        var (a, b) = await FriendsAsync();
        using var _a = a;
        using var _b = b;

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, "/api/social/bans", new { userId = a.Id.Value }));

        Assert.Equal(0, (await JsonAsync(await GetAsync(a.Client, "/api/social/friends"))).GetArrayLength());
        Assert.Equal(0, (await JsonAsync(await GetAsync(b.Client, "/api/social/friends"))).GetArrayLength());
        Assert.Equal(DirectChatState.Frozen, await DirectStateAsync(a.Id, b.Id));
        Assert.Equal(DirectChatState.Frozen, await DirectStateAsync(b.Id, a.Id));

        // The banned user cannot contact the banner, and the banner cannot re-friend without unbanning.
        var blocked = await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username });
        AssertStatus(HttpStatusCode.Forbidden, blocked);
        Assert.Equal("social.contact_blocked", await ProblemCodeAsync(blocked));
        AssertStatus(HttpStatusCode.Forbidden, await PostAsync(b.Client, "/api/social/friend-requests", new { username = a.Username }));

        Assert.Contains(Events.Of<UserBanned>(), e => e.BannedBy == b.Id && e.BannedUser == a.Id);
        Assert.Contains(Events.Of<FriendshipEnded>(), e => (e.A == b.Id && e.B == a.Id) || (e.A == a.Id && e.B == b.Id));
        var bans = await JsonAsync(await GetAsync(b.Client, "/api/social/bans"));
        Assert.Equal(a.Username, bans[0].GetProperty("username").GetString());
    }

    [Fact]
    public async Task INV41_INV42_ban_freezes_dm_history_read_only_for_both_sides()
    {
        var (a, b) = await FriendsAsync();
        using var _a = a;
        using var _b = b;
        var dm = await _host.CreateDirectConversationAsync(a.Id, b.Id);

        Assert.Equal(ConversationAccess.ReadWrite, await AccessAsync(dm, a.Id));
        Assert.Equal(ConversationAccess.ReadWrite, await AccessAsync(dm, b.Id));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(a.Client, "/api/social/bans", new { userId = b.Id.Value }));

        // History stays visible (never Denied) but is frozen (ReadOnly) for both participants.
        Assert.Equal(ConversationAccess.ReadOnly, await AccessAsync(dm, a.Id));
        Assert.Equal(ConversationAccess.ReadOnly, await AccessAsync(dm, b.Id));
    }

    [Fact]
    public async Task INV41_ban_removes_pending_requests_and_is_idempotent()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        AssertStatus(HttpStatusCode.Created, await PostAsync(b.Client, "/api/social/friend-requests", new { username = a.Username }));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(a.Client, "/api/social/bans", new { userId = b.Id.Value }));
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(a.Client, "/api/social/bans", new { userId = b.Id.Value }));

        var requests = await JsonAsync(await GetAsync(a.Client, "/api/social/friend-requests"));
        Assert.Equal(0, requests.GetProperty("incoming").GetArrayLength());
        Assert.Single(Events.Of<UserBanned>(), e => e.BannedBy == a.Id && e.BannedUser == b.Id);
        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(a.Client, "/api/social/bans", new { userId = a.Id.Value }));
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(a.Client, "/api/social/bans", new { userId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task INV42_unfriend_without_ban_makes_dm_read_only_and_unban_does_not_restore_friendship()
    {
        var (a, b) = await FriendsAsync();
        using var _a = a;
        using var _b = b;
        var dm = await _host.CreateDirectConversationAsync(a.Id, b.Id);

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(a.Client, $"/api/social/friends/{b.Id.Value}"));
        Assert.Equal(DirectChatState.NotFriends, await DirectStateAsync(a.Id, b.Id));
        Assert.Equal(ConversationAccess.ReadOnly, await AccessAsync(dm, b.Id));
        AssertStatus(HttpStatusCode.NotFound, await DeleteAsync(a.Client, $"/api/social/friends/{b.Id.Value}"));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(a.Client, "/api/social/bans", new { userId = b.Id.Value }));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(a.Client, $"/api/social/bans/{b.Id.Value}"));
        Assert.Equal(DirectChatState.NotFriends, await DirectStateAsync(a.Id, b.Id));
        AssertStatus(HttpStatusCode.NotFound, await DeleteAsync(a.Client, $"/api/social/bans/{b.Id.Value}"));
    }

    [Fact]
    public async Task INV40_accept_racing_with_cancel_has_exactly_one_winner_and_never_a_500()
    {
        for (var i = 0; i < 8; i++)
        {
            using var a = await _host.NewUserAsync();
            using var b = await _host.NewUserAsync();
            var id = (await JsonAsync(await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }))).GetProperty("id").GetGuid();

            var accept = PostAsync(b.Client, $"/api/social/friend-requests/{id}/accept");
            var cancel = DeleteAsync(a.Client, $"/api/social/friend-requests/{id}");
            var results = await Task.WhenAll(accept, cancel);

            Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(results, r => r.StatusCode == HttpStatusCode.NotFound);
            var expected = results[0].StatusCode == HttpStatusCode.NoContent ? DirectChatState.Active : DirectChatState.NotFriends;
            Assert.Equal(expected, await DirectStateAsync(a.Id, b.Id));
        }
    }

    [Fact]
    public async Task INV41_accept_racing_with_a_ban_never_leaves_a_friendship()
    {
        for (var i = 0; i < 8; i++)
        {
            using var a = await _host.NewUserAsync();
            using var b = await _host.NewUserAsync();
            var id = (await JsonAsync(await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }))).GetProperty("id").GetGuid();

            var results = await Task.WhenAll(
                PostAsync(b.Client, $"/api/social/friend-requests/{id}/accept"),
                PostAsync(a.Client, "/api/social/bans", new { userId = b.Id.Value }));

            Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound));
            Assert.Equal(HttpStatusCode.NoContent, results[1].StatusCode);
            Assert.Equal(DirectChatState.Frozen, await DirectStateAsync(a.Id, b.Id));
            Assert.Equal(0L, await fx.ScalarAsync<long>(
                "SELECT count(*) FROM social.friendships WHERE user_low_id IN ($1, $2) AND user_high_id IN ($1, $2)", a.Id.Value, b.Id.Value));
        }
    }

    [Fact]
    public async Task INV40_opposite_requests_cannot_both_be_pending_even_under_a_race()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();

        var results = await Task.WhenAll(
            PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }),
            PostAsync(b.Client, "/api/social/friend-requests", new { username = a.Username }));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM social.friend_requests WHERE from_user_id IN ($1, $2) AND to_user_id IN ($1, $2)", a.Id.Value, b.Id.Value));
    }
}
