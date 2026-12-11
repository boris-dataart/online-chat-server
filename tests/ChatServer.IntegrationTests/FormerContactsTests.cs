using System.Net;
using System.Net.Http.Json;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

internal sealed record FormerContactView(Guid ConversationId, Guid UserId, string Username, string Reason);

internal sealed record FormerContactsView(List<FormerContactView> Contacts);

internal sealed record DirectView(Guid Id, string Kind, Guid? RoomId, Guid? OtherUserId, string Access, string? Reason);

/// <summary>
/// Frozen personal chats with former friends (issue #22, ADR-0025): Messaging lists the caller's own personal chats and asks
/// Social, per peer, through <c>IDirectChatPolicy</c>. Fail closed (INV-52): an unknown state lists nothing.
/// </summary>
public sealed class FormerContactsTests(ChatServerFixture fx)
{
    private readonly World _w = new(fx);

    [Fact]
    public async Task INV42_unfriending_lists_the_chat_as_no_longer_friends_and_keeps_the_history()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.SendAsync(alice, dm.Id, "before the split");
        Assert.Empty((await FormerAsync(alice)).Contacts);

        await _w.UnfriendAsync(alice, bob);

        foreach (var (me, other) in new[] { (alice, bob), (bob, alice) })
        {
            var entry = Assert.Single((await FormerAsync(me)).Contacts);
            Assert.Equal(dm.Id, entry.ConversationId);
            Assert.Equal(other.Id, entry.UserId);
            Assert.Equal("no_longer_friends", entry.Reason);
            Assert.Equal("before the split", Assert.Single((await _w.HistoryAsync(me, dm.Id)).Messages).Text);
        }

        var reopened = await OpenAsync(alice, bob);
        Assert.Equal("readonly", reopened.Access);
        Assert.Equal("no_longer_friends", reopened.Reason);
    }

    [Fact]
    public async Task INV41_a_ban_lists_the_chat_as_blocked_for_the_banner_and_as_no_longer_friends_for_the_banned_user()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();

        await _w.BanUserAsync(alice, bob);

        var banner = Assert.Single((await FormerAsync(alice)).Contacts);
        Assert.Equal(dm.Id, banner.ConversationId);
        Assert.Equal("blocked", banner.Reason);
        Assert.Equal("blocked", (await OpenAsync(alice, bob)).Reason);

        // The banned user must not learn who ended it: a ban looks like an unfriending to them (INV-41, ADR-0022).
        var banned = Assert.Single((await FormerAsync(bob)).Contacts);
        Assert.Equal("no_longer_friends", banned.Reason);
        Assert.Equal("no_longer_friends", (await OpenAsync(bob, alice)).Reason);
    }

    [Fact]
    public async Task INV41_a_ban_in_both_directions_is_blocked_for_each_banner()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();
        await _w.BanUserAsync(alice, bob);
        await _w.BanUserAsync(bob, alice);

        Assert.Equal("blocked", Assert.Single((await FormerAsync(alice)).Contacts).Reason);
        Assert.Equal("blocked", Assert.Single((await FormerAsync(bob)).Contacts).Reason);
    }

    [Fact]
    public async Task INV52_a_third_user_and_a_current_friend_are_never_listed()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();
        var carol = await _w.UserAsync();
        await _w.BefriendAsync(alice, carol);
        await _w.DirectAsync(alice, carol);
        var eve = await _w.UserAsync();
        await _w.UnfriendAsync(alice, bob);

        var mine = await FormerAsync(alice);

        Assert.Equal(bob.Id, Assert.Single(mine.Contacts).UserId);
        Assert.Empty((await FormerAsync(eve)).Contacts);
        Assert.Empty((await FormerAsync(carol)).Contacts);
    }

    [Fact]
    public async Task INV42_a_user_with_no_personal_chats_gets_an_empty_list()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);

        Assert.Empty((await FormerAsync(alice)).Contacts);
    }

    [Fact]
    public async Task INV42_befriending_again_moves_the_chat_back_to_the_friends()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.UnfriendAsync(alice, bob);
        Assert.Single((await FormerAsync(alice)).Contacts);

        await _w.BefriendAsync(alice, bob);

        Assert.Empty((await FormerAsync(alice)).Contacts);
        Assert.Empty((await FormerAsync(bob)).Contacts);
        var reopened = await OpenAsync(alice, bob);
        Assert.Equal(dm.Id, reopened.Id);
        Assert.Equal("readwrite", reopened.Access);
        Assert.Null(reopened.Reason);
    }

    [Fact]
    public async Task INV42_unbanning_without_a_friendship_leaves_the_chat_as_no_longer_friends()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();
        await _w.BanUserAsync(alice, bob);
        await fx.ExecuteAsync("DELETE FROM social.user_bans WHERE banner_id = $1 AND banned_id = $2", alice.Id, bob.Id);

        Assert.Equal("no_longer_friends", Assert.Single((await FormerAsync(alice)).Contacts).Reason);
    }

    [Fact]
    public async Task INV25_a_deleted_peer_is_listed_as_Deleted_user_and_the_chat_still_opens_read_only()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.SendAsync(bob, dm.Id, "last words");
        // What account deletion leaves behind: no user, no friendship, no ban; the conversation and its messages stay (INV-25).
        await _w.UnfriendAsync(alice, bob);
        await fx.ExecuteAsync("DELETE FROM identity.sessions WHERE user_id = $1", bob.Id);
        await fx.ExecuteAsync("DELETE FROM identity.users WHERE id = $1", bob.Id);

        var entry = Assert.Single((await FormerAsync(alice)).Contacts);

        Assert.Equal(UserSummary.DeletedUserName, entry.Username);
        Assert.Equal(bob.Id, entry.UserId);
        Assert.Equal("no_longer_friends", entry.Reason);
        var opened = await OpenAsync(alice, bob);
        Assert.Equal(dm.Id, opened.Id);
        Assert.Equal("readonly", opened.Access);
        Assert.Equal("last words", Assert.Single((await _w.HistoryAsync(alice, dm.Id)).Messages).Text);
    }

    [Fact]
    public async Task INV25_opening_a_chat_with_an_unknown_user_is_still_404_when_there_is_no_conversation()
    {
        var alice = await _w.UserAsync();

        using var unknown = await alice.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = Guid.CreateVersion7() }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task INV52_when_the_policy_read_fails_nothing_is_listed_and_the_call_fails()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();
        await _w.UnfriendAsync(alice, bob);
        using var broken = WithPolicy<ThrowingPolicy>();

        var aliceOnBroken = On(broken, alice);
        using var response = await aliceOnBroken.Http.GetAsync(new Uri("/api/messaging/former-contacts", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain(bob.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task INV52_a_peer_whose_state_the_policy_does_not_report_gets_no_entry()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();
        await _w.UnfriendAsync(alice, bob);
        using var silent = WithPolicy<SilentPolicy>();

        var aliceOnSilent = On(silent, alice);
        using var response = await aliceOnSilent.Http.GetAsync(new Uri("/api/messaging/former-contacts", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<FormerContactsView>(TestContext.Current.CancellationToken))!.Contacts);
    }

    [Fact]
    public async Task INV52_the_policy_contract_reports_the_viewers_side_only()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();
        var carol = await _w.UserAsync();
        await _w.BanUserAsync(alice, bob);
        var peers = new List<UserId> { new(bob.Id), new(carol.Id) };

        var aliceSide = await StandingsAsync(alice, peers);
        var bobSide = await StandingsAsync(bob, [new(alice.Id)]);

        Assert.Equal(DirectChatStanding.BlockedByViewer, aliceSide[new UserId(bob.Id)]);
        Assert.Equal(DirectChatStanding.Ended, aliceSide[new UserId(carol.Id)]);
        Assert.Equal(DirectChatStanding.Ended, bobSide[new UserId(alice.Id)]);
        Assert.Empty(await StandingsAsync(alice, []));
    }

    [Fact]
    public async Task INV41_a_ban_row_next_to_a_friendship_row_still_reads_as_not_friends()
    {
        // A ban removes the friendship in one transaction, so the two never coexist; if they ever did, the ban must win.
        var (alice, bob, _) = await FriendsWithDmAsync();
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, now())", alice.Id, bob.Id);

        Assert.Equal(DirectChatStanding.BlockedByViewer, (await StandingsAsync(alice, [new(bob.Id)]))[new UserId(bob.Id)]);
        Assert.Equal(DirectChatStanding.Ended, (await StandingsAsync(bob, [new(alice.Id)]))[new UserId(alice.Id)]);
        Assert.Equal("blocked", Assert.Single((await FormerAsync(alice)).Contacts).Reason);
        Assert.Equal("no_longer_friends", Assert.Single((await FormerAsync(bob)).Contacts).Reason);
    }

    [Fact]
    public async Task INV52_the_policy_contract_reports_current_friends_as_friends()
    {
        var (alice, bob, _) = await FriendsWithDmAsync();

        var standings = await StandingsAsync(alice, [new(bob.Id)]);

        Assert.Equal(DirectChatStanding.Friends, standings[new UserId(bob.Id)]);
    }

    [Fact]
    public async Task Former_contacts_require_authentication()
    {
        using var anonymous = fx.Factory.CreateClient();

        using var response = await anonymous.GetAsync(new Uri("/api/messaging/former-contacts", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- helpers -------------------------------------------------------------------------------

    private async Task<(TestUser Alice, TestUser Bob, ConversationView Dm)> FriendsWithDmAsync()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        return (alice, bob, await _w.DirectAsync(alice, bob));
    }

    private static async Task<FormerContactsView> FormerAsync(TestUser me)
    {
        using var response = await me.Http.GetAsync(new Uri("/api/messaging/former-contacts", UriKind.Relative), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<FormerContactsView>(TestContext.Current.CancellationToken))!;
    }

    private static async Task<DirectView> OpenAsync(TestUser me, TestUser other)
    {
        using var response = await me.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = other.Id }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DirectView>(TestContext.Current.CancellationToken))!;
    }

    private async Task<IReadOnlyDictionary<UserId, DirectChatStanding>> StandingsAsync(TestUser viewer, IReadOnlyCollection<UserId> peers)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDirectChatPolicy>()
            .GetStandingsAsync(new UserId(viewer.Id), peers, TestContext.Current.CancellationToken);
    }

    /// <summary>The same signed-in user, talking to a host whose services were swapped.</summary>
    private static TestUser On(WebApplicationFactory<Program> host, TestUser user)
    {
        var http = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        http.DefaultRequestHeaders.Add("Cookie", $"chat_session={user.Token}");
        http.DefaultRequestHeaders.Add("X-Requested-With", "chat-web");
        return new TestUser(user.Id, user.Token, http);
    }

    private WebApplicationFactory<Program> WithPolicy<T>() where T : class, IDirectChatPolicy
        => fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Scoped<IDirectChatPolicy, T>())));

    private sealed class ThrowingPolicy : IDirectChatPolicy
    {
        public Task<DirectChatState> GetStateAsync(UserId a, UserId b, CancellationToken cancellationToken)
            => throw new InvalidOperationException("social store unavailable");

        public Task<IReadOnlyDictionary<UserId, DirectChatStanding>> GetStandingsAsync(
            UserId viewer, IReadOnlyCollection<UserId> peers, CancellationToken cancellationToken)
            => throw new InvalidOperationException("social store unavailable");
    }

    /// <summary>A policy that knows nothing: no state for any peer.</summary>
    private sealed class SilentPolicy : IDirectChatPolicy
    {
        public Task<DirectChatState> GetStateAsync(UserId a, UserId b, CancellationToken cancellationToken)
            => Task.FromResult(DirectChatState.NotFriends);

        public Task<IReadOnlyDictionary<UserId, DirectChatStanding>> GetStandingsAsync(
            UserId viewer, IReadOnlyCollection<UserId> peers, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<UserId, DirectChatStanding>>(new Dictionary<UserId, DirectChatStanding>());
    }
}
