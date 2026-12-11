using System.Diagnostics;
using System.Net;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using static ChatServer.IntegrationTests.SocialRoomsHost;

namespace ChatServer.IntegrationTests;

/// <summary>Second-audit coverage: user directory batch lookup, deletion handlers, full rooms, observers at scale.</summary>
public sealed class SocialRoomsAuditTests(ChatServerFixture fx)
{
    private readonly SocialRoomsHost _host = new(fx);

    [Fact]
    public async Task FindManyAsync_handles_empty_unknown_duplicate_and_large_inputs()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();

        async Task<IReadOnlyDictionary<UserId, UserSummary>> Find(IReadOnlyCollection<UserId> ids)
            => await WithScopeAsync(sp => sp.GetRequiredService<IUserDirectory>().FindManyAsync(ids, TestContext.Current.CancellationToken));

        Assert.Empty(await Find([]));

        var found = await Find([a.Id, a.Id, b.Id, UserId.New()]);
        Assert.Equal(2, found.Count);
        Assert.Equal(a.Username, found[a.Id].Username);

        var many = Enumerable.Range(0, 1000).Select(_ => UserId.New()).Append(a.Id).ToList();
        var large = await Find(many);
        Assert.Equal([a.Id], large.Keys);
    }

    [Fact]
    public async Task INV25_FindExistingIdsAsync_returns_exactly_the_ids_that_exist()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        var gone = UserId.New();

        async Task<IReadOnlySet<UserId>> Find(IReadOnlyCollection<UserId> ids)
            => await WithScopeAsync(sp => sp.GetRequiredService<IUserDirectory>().FindExistingIdsAsync(ids, TestContext.Current.CancellationToken));

        Assert.Empty(await Find([]));
        Assert.Empty(await Find([gone]));
        Assert.Equal(new HashSet<UserId> { a.Id, b.Id }, await Find([a.Id, gone, b.Id, a.Id]));
    }

    [Fact]
    public async Task INV25_user_deleted_handlers_remove_every_trace_and_are_idempotent()
    {
        var user = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var room = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 2, $3, now())",
            room, "audit-" + room.ToString("N")[^10..], other);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", room, other);
        await fx.ExecuteAsync("INSERT INTO rooms.room_invitations (id, room_id, invitee_id, inviter_id, created_at) VALUES ($1, $2, $3, $4, now())",
            Guid.CreateVersion7(), room, user, other);
        await fx.ExecuteAsync("INSERT INTO rooms.room_invitations (id, room_id, invitee_id, inviter_id, created_at) VALUES ($1, $2, $3, $4, now())",
            Guid.CreateVersion7(), room, other, user);
        await fx.ExecuteAsync("INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", room, user, other);
        await fx.ExecuteAsync("INSERT INTO social.friend_requests (id, from_user_id, to_user_id, created_at) VALUES ($1, $2, $3, now())", Guid.CreateVersion7(), user, other);
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, now())", other, user);
        var (low, high) = user.CompareTo(other) < 0 ? (user, other) : (other, user);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);

        async Task Run() => await WithScopeAsync(async sp =>
        {
            await sp.PublishFromIdentityAsync(new UserDeleted(new UserId(user)));
            return 0;
        });

        await Run();
        var endedAfterFirst = Events.Of<FriendshipEnded>().Count(e => e.A == new UserId(user) || e.B == new UserId(user));
        await Run();

        Assert.Equal(1, endedAfterFirst);
        Assert.Equal(endedAfterFirst, Events.Of<FriendshipEnded>().Count(e => e.A == new UserId(user) || e.B == new UserId(user))); // no re-publish
        foreach (var sql in new[]
        {
            "SELECT count(*) FROM rooms.room_invitations WHERE invitee_id = $1 OR inviter_id = $1",
            "SELECT count(*) FROM rooms.room_bans WHERE user_id = $1",
            "SELECT count(*) FROM social.friend_requests WHERE from_user_id = $1 OR to_user_id = $1",
            "SELECT count(*) FROM social.user_bans WHERE banner_id = $1 OR banned_id = $1",
            "SELECT count(*) FROM social.friendships WHERE user_low_id = $1 OR user_high_id = $1",
        })
        {
            Assert.Equal(0L, await fx.ScalarAsync<long>(sql, user));
        }

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", room)); // not owned by the user
    }

    [Fact]
    public async Task INV02_a_valid_invitation_survives_a_join_refused_because_the_room_is_full()
    {
        using var owner = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        var roomId = (await JsonAsync(await PostAsync(owner.Client, "/api/rooms", new { name = UniqueName("full"), visibility = "private" }))).GetProperty("id").GetGuid();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) SELECT $1, gen_random_uuid(), 1, now() FROM generate_series(1, 999)", roomId);
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(owner.Client, $"/api/rooms/{roomId}/invitations", new { userId = invitee.Id.Value }));

        var join = await PostAsync(invitee.Client, $"/api/rooms/{roomId}/join");

        AssertStatus(HttpStatusCode.Conflict, join);
        Assert.Equal("rooms.full", await ProblemCodeAsync(join));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_invitations WHERE room_id = $1 AND invitee_id = $2", roomId, invitee.Id.Value));
    }

    [Fact]
    public async Task Co_member_observers_stay_correct_and_fast_in_a_1000_member_room()
    {
        using var owner = await _host.NewUserAsync();
        var roomId = (await JsonAsync(await PostAsync(owner.Client, "/api/rooms", new { name = UniqueName("big"), visibility = "public" }))).GetProperty("id").GetGuid();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) SELECT $1, gen_random_uuid(), 1, now() FROM generate_series(1, 999)", roomId);
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) SELECT room_id, user_id, $2, now() FROM (SELECT room_id, user_id FROM rooms.room_members WHERE room_id = $1 AND role = 1 LIMIT 10) x",
            roomId, owner.Id.Value);

        var clock = Stopwatch.StartNew();
        var observers = await WithScopeAsync(sp => sp.GetServices<IPresenceObserverSource>()
            .Single(s => s.GetType().Name == "CoMemberPresenceObserverSource")
            .GetObserversAsync(owner.Id, TestContext.Current.CancellationToken));
        clock.Stop();

        Assert.Equal(989, observers.Count); // 999 others minus 10 banned (stale rows)
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"observer lookup took {clock.Elapsed}"); // INV-04 budget
    }
}
