using System.Net;
using ChatServer.Modules.Rooms.Application;
using ChatServer.Modules.Social.Application;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using static ChatServer.IntegrationTests.SocialRoomsHost;

namespace ChatServer.IntegrationTests;

/// <summary>Who may see a user's presence: friends (Social) and room co-members (Rooms), per ADR-0012.</summary>
public sealed class PresenceObserverSourceTests(ChatServerFixture fx)
{
    private readonly SocialRoomsHost _host = new(fx);

    private static Task<IReadOnlyCollection<UserId>> ObserversAsync<TSource>(UserId subject)
        where TSource : class, IPresenceObserverSource
        => WithScopeAsync(sp => sp.GetServices<IPresenceObserverSource>().OfType<TSource>().Single()
            .GetObserversAsync(subject, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Both_sources_are_registered_with_the_host()
    {
        var types = await WithScopeAsync(sp => Task.FromResult(
            sp.GetServices<IPresenceObserverSource>().Select(s => s.GetType()).ToList()));

        Assert.Contains(typeof(FriendsPresenceObserverSource), types);
        Assert.Contains(typeof(CoMemberPresenceObserverSource), types);
    }

    [Fact]
    public async Task Friends_see_presence_until_the_friendship_ends_by_ban_INV41()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        using var stranger = await _host.NewUserAsync();
        var id = (await JsonAsync(await PostAsync(a.Client, "/api/social/friend-requests", new { username = b.Username }))).GetProperty("id").GetGuid();

        Assert.Empty(await ObserversAsync<FriendsPresenceObserverSource>(a.Id)); // pending is not a friendship
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, $"/api/social/friend-requests/{id}/accept"));

        Assert.Equal([b.Id], await ObserversAsync<FriendsPresenceObserverSource>(a.Id));
        Assert.Equal([a.Id], await ObserversAsync<FriendsPresenceObserverSource>(b.Id));
        Assert.DoesNotContain(stranger.Id, await ObserversAsync<FriendsPresenceObserverSource>(a.Id));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, "/api/social/bans", new { userId = a.Id.Value }));
        Assert.Empty(await ObserversAsync<FriendsPresenceObserverSource>(a.Id));
        Assert.Empty(await ObserversAsync<FriendsPresenceObserverSource>(b.Id));
    }

    [Fact]
    public async Task Room_co_members_see_presence_but_banned_and_departed_users_do_not_INV66_INV68()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var leaver = await _host.NewUserAsync();
        using var banned = await _host.NewUserAsync();
        using var outsider = await _host.NewUserAsync();
        var created = await PostAsync(owner.Client, "/api/rooms", new { name = UniqueName("obs"), visibility = "public" });
        var roomId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        foreach (var u in new[] { member, leaver, banned })
        {
            AssertStatus(HttpStatusCode.NoContent, await PostAsync(u.Client, $"/api/rooms/{roomId}/join"));
        }

        var before = await ObserversAsync<CoMemberPresenceObserverSource>(member.Id);
        Assert.Equivalent(new[] { owner.Id, leaver.Id, banned.Id }, before, strict: false);
        Assert.DoesNotContain(outsider.Id, before);
        Assert.DoesNotContain(member.Id, before); // never the subject itself

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(leaver.Client, $"/api/rooms/{roomId}/leave"));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{banned.Id.Value}"));

        var after = await ObserversAsync<CoMemberPresenceObserverSource>(member.Id);
        Assert.Equal([owner.Id], after);
        Assert.Empty(await ObserversAsync<CoMemberPresenceObserverSource>(banned.Id)); // banned user observes nobody
        Assert.Empty(await ObserversAsync<CoMemberPresenceObserverSource>(outsider.Id));
    }

    [Fact]
    public async Task Users_sharing_several_rooms_are_listed_once()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        for (var i = 0; i < 2; i++)
        {
            var roomId = (await JsonAsync(await PostAsync(a.Client, "/api/rooms", new { name = UniqueName("dup"), visibility = "public" }))).GetProperty("id").GetGuid();
            AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, $"/api/rooms/{roomId}/join"));
        }

        Assert.Equal([b.Id], await ObserversAsync<CoMemberPresenceObserverSource>(a.Id));
    }
}
