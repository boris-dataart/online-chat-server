using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Sweeps;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static ChatServer.IntegrationTests.SocialRoomsHost;

namespace ChatServer.IntegrationTests;

/// <summary>
/// ADR-0030: the reconciliation sweep removes what the <c>UserDeleted</c> handlers could not, because the row arrived after they ran.
/// The Host's polling loop is off in tests (<c>DeletedUserSweep:Enabled=false</c>), so each test drives one pass by hand.
/// </summary>
public sealed class DeletedUserSweepTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SocialRoomsHost _host = new(fx);

    private static Task<int> SweepAsync(IServiceProvider sp)
        => sp.GetServices<IDeletedUserSweep>().ToList().Aggregate(
            Task.FromResult(0), async (total, sweep) => await total + await sweep.SweepAsync(Ct));

    private static Task<int> SweepAsync() => WithScopeAsync(sp => SweepAsync(sp));

    /// <summary>An account that was deleted: its identity row is gone and the <c>UserDeleted</c> handlers have already run.</summary>
    private async Task<Guid> DeletedUserAsync()
    {
        var (id, sessionId, _) = await fx.CreateUserWithSessionAsync();
        await fx.ExecuteAsync("DELETE FROM identity.sessions WHERE id = $1", sessionId);
        await fx.ExecuteAsync("DELETE FROM identity.users WHERE id = $1", id);
        await WithScopeAsync(async sp =>
        {
            await sp.PublishFromIdentityAsync(new UserDeleted(new UserId(id)));
            return 0;
        });
        return id;
    }

    private async Task<Guid> RoomAsync(Guid owner, bool ownerRow = true)
    {
        var room = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            room, "sweep-" + room.ToString("N")[^12..], owner);
        if (ownerRow)
        {
            await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", room, owner);
        }

        return room;
    }

    private Task AddMemberAsync(Guid room, Guid user)
        => fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", room, user);

    private Task AddInvitationAsync(Guid room, Guid invitee, Guid inviter)
        => fx.ExecuteAsync(
            "INSERT INTO rooms.room_invitations (id, room_id, invitee_id, inviter_id, created_at) VALUES ($1, $2, $3, $4, now())",
            Guid.CreateVersion7(), room, invitee, inviter);

    private Task AddBanAsync(Guid room, Guid user, Guid by)
        => fx.ExecuteAsync("INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", room, user, by);

    private Task<long> CountAsync(string sql, params object[] args) => fx.ScalarAsync<long>(sql, args);

    [Fact]
    public async Task INV02_INV25_a_ghost_member_that_committed_after_the_handler_is_removed_and_no_longer_counts()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        using var invitedByGhost = await _host.NewUserAsync();
        var ghost = await DeletedUserAsync();
        var room = await RoomAsync(owner.Id.Value);
        await AddMemberAsync(room, member.Id.Value);

        // The late commit: a join, invite and ban that were already past authentication when the handler ran.
        await AddMemberAsync(room, ghost);
        await AddInvitationAsync(room, ghost, owner.Id.Value);
        await AddInvitationAsync(room, invitedByGhost.Id.Value, ghost);
        await AddBanAsync(room, ghost, owner.Id.Value);
        await AddInvitationAsync(room, invitee.Id.Value, owner.Id.Value); // a live invitation, which must survive

        Assert.Equal(3L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1", room));

        var removed = await SweepAsync();

        Assert.True(removed >= 4);
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", room, ghost));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.room_invitations WHERE room_id = $1 AND (invitee_id = $2 OR inviter_id = $2)", room, ghost));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.room_bans WHERE room_id = $1 AND user_id = $2", room, ghost));
        Assert.Equal(2L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1", room)); // owner and member only: INV-02 counts live users
        Assert.Contains(Events.Of<RoomMemberRemoved>(), e => e.RoomId == new RoomId(room) && e.UserId == new UserId(ghost) && e.RemovedBy is null);

        // Rows of existing users are never touched.
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", room, member.Id.Value));
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM rooms.room_invitations WHERE room_id = $1 AND invitee_id = $2", room, invitee.Id.Value));
        using var view = await GetAsync(owner.Client, $"/api/rooms/{room}");
        Assert.Equal(2, (await JsonAsync(view)).GetProperty("memberCount").GetInt32());

        Assert.Equal(0, await SweepAsync()); // idempotent
    }

    [Fact]
    public async Task INV25_a_ghost_friendship_request_and_ban_that_committed_after_the_handler_are_removed()
    {
        using var alice = await _host.NewUserAsync();
        using var bob = await _host.NewUserAsync();
        var ghost = await DeletedUserAsync();
        var (low, high) = ghost.CompareTo(alice.Id.Value) < 0 ? (ghost, alice.Id.Value) : (alice.Id.Value, ghost);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);
        await fx.ExecuteAsync("INSERT INTO social.friend_requests (id, from_user_id, to_user_id, created_at) VALUES ($1, $2, $3, now())", Guid.CreateVersion7(), ghost, bob.Id.Value);
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, now())", alice.Id.Value, ghost);
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, now())", ghost, bob.Id.Value);

        // A live pair, which must survive.
        var (aLow, aHigh) = alice.Id.Value.CompareTo(bob.Id.Value) < 0 ? (alice.Id.Value, bob.Id.Value) : (bob.Id.Value, alice.Id.Value);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", aLow, aHigh);

        await SweepAsync();

        foreach (var sql in new[]
        {
            "SELECT count(*) FROM social.friendships WHERE user_low_id = $1 OR user_high_id = $1",
            "SELECT count(*) FROM social.friend_requests WHERE from_user_id = $1 OR to_user_id = $1",
            "SELECT count(*) FROM social.user_bans WHERE banner_id = $1 OR banned_id = $1",
        })
        {
            Assert.Equal(0L, await CountAsync(sql, ghost));
        }

        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM social.friendships WHERE user_low_id = $1 AND user_high_id = $2", aLow, aHigh));
        Assert.Contains(Events.Of<FriendshipEnded>(), e => (e.A == new UserId(ghost) && e.B == alice.Id) || (e.B == new UserId(ghost) && e.A == alice.Id));
        Assert.Equal(0, await SweepAsync());
    }

    [Fact]
    public async Task INV25_INV70_INV54_an_ownerless_room_is_purged_with_its_messages_attachment_rows_and_then_files()
    {
        using var member = await _host.NewUserAsync();
        var ghostOwner = await DeletedUserAsync();
        var room = await RoomAsync(ghostOwner); // the room a create in flight left behind
        await AddMemberAsync(room, member.Id.Value);
        var conversation = await _host.CreateRoomConversationAsync(room);
        await fx.ExecuteAsync(
            "INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'hi', now())", conversation, member.Id.Value);
        var key = $"2026/12/{Guid.NewGuid():N}";
        var file = Path.Combine(fx.AttachmentRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3], Ct);
        await fx.ExecuteAsync(
            "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
            "VALUES ($1, $2, $3, 'spec-v3.pdf', 'application/pdf', 3, 2, $4, now())",
            Guid.CreateVersion7(), conversation, member.Id.Value, key);

        // A live room next to it must survive.
        using var liveOwner = await _host.NewUserAsync();
        var liveRoom = await RoomAsync(liveOwner.Id.Value);

        await SweepAsync();

        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.rooms WHERE id = $1", room));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1", room));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", conversation)); // INV-70
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", conversation)); // INV-54: rows first
        Assert.False(File.Exists(file)); // then the file
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM rooms.rooms WHERE id = $1", liveRoom));
        Assert.Contains(Events.Of<RoomDeleted>(), e => e.RoomId == new RoomId(room));
        Assert.Contains(Events.Of<RoomMemberRemoved>(), e => e.RoomId == new RoomId(room) && e.UserId == member.Id);
    }

    [Fact]
    public async Task INV25_a_failing_directory_read_removes_nothing()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        var ghost = await DeletedUserAsync();
        var room = await RoomAsync(owner.Id.Value);
        await AddMemberAsync(room, ghost);
        var ghostRoom = await RoomAsync(Guid.CreateVersion7());
        var (low, high) = ghost.CompareTo(member.Id.Value) < 0 ? (ghost, member.Id.Value) : (member.Id.Value, ghost);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);

        using var broken = Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            var directory = s.Single(d => d.ServiceType == typeof(IUserDirectory));
            s.Remove(directory);
            s.AddScoped<IUserDirectory, FailingDirectory>();
        }));
        await using var scope = broken.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() => SweepAsync(scope.ServiceProvider));

        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", room, ghost));
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM rooms.rooms WHERE id = $1", ghostRoom));
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM social.friendships WHERE user_low_id = $1 AND user_high_id = $2", low, high));

        // The next pass, with a working directory, does the work.
        await SweepAsync();
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", room, ghost));
    }

    [Fact]
    public async Task INV25_the_scan_walks_every_batch_so_ghosts_after_a_full_page_of_live_users_are_found()
    {
        var room = await RoomAsync((await _host.NewUserAsync()).Id.Value);
        var live = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            using var user = await _host.NewUserAsync();
            live.Add(user.Id.Value);
            await AddMemberAsync(room, user.Id.Value);
        }

        var ghosts = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToList(); // never had an identity row
        foreach (var ghost in ghosts)
        {
            await AddMemberAsync(room, ghost);
        }

        using var small = Factory.WithWebHostBuilder(b => b.UseSetting("DeletedUserSweep:BatchSize", "2"));
        await using var scope = small.Services.CreateAsyncScope();

        await SweepAsync(scope.ServiceProvider);

        foreach (var ghost in ghosts)
        {
            Assert.Equal(0L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", room, ghost));
        }

        foreach (var user in live)
        {
            Assert.Equal(1L, await CountAsync("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", room, user));
        }
    }

    [Fact]
    public async Task INV25_a_host_with_an_out_of_range_sweep_interval_refuses_to_start()
    {
        using var host = Factory.WithWebHostBuilder(b => b.UseSetting("DeletedUserSweep:IntervalSeconds", "0"));

        var failure = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var client = host.CreateClient();
            await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);
        });

        Assert.Contains("DeletedUserSweep:IntervalSeconds", failure.ToString(), StringComparison.Ordinal);
    }

    private sealed class FailingDirectory : IUserDirectory
    {
        private static InvalidOperationException Down() => new("The directory is unavailable.");

        public Task<UserSummary?> FindByIdAsync(UserId id, CancellationToken cancellationToken) => throw Down();

        public Task<UserSummary?> FindByUsernameAsync(string username, CancellationToken cancellationToken) => throw Down();

        public Task<IReadOnlyDictionary<UserId, UserSummary>> FindManyAsync(IReadOnlyCollection<UserId> ids, CancellationToken cancellationToken) => throw Down();

        public Task<IReadOnlySet<UserId>> FindExistingIdsAsync(IReadOnlyCollection<UserId> ids, CancellationToken cancellationToken) => throw Down();
    }
}
