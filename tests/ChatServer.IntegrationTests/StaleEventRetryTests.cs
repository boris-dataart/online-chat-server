using System.Net;
using ChatServer.Host.Realtime;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static ChatServer.IntegrationTests.SocialRoomsHost;

namespace ChatServer.IntegrationTests;

/// <summary>
/// ADR-0015: delivery order is not guaranteed, so a late retry of an old event must not undo what happened after it.
/// </summary>
public sealed class StaleEventRetryTests(ChatServerFixture fx)
{
    private readonly SocialRoomsHost _host = new(fx);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV41_stale_UserBanned_retry_keeps_post_unban_invitation()
    {
        using var inviter = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var created = await PostAsync(inviter.Client, "/api/rooms", new { name = $"stale-{tag}", description = "", visibility = "private" });
        AssertStatus(HttpStatusCode.Created, created);
        var roomId = (await JsonAsync(created)).GetProperty("id").GetGuid();

        // invitee bans inviter, then unbans: pending invitations are gone and new ones are allowed again.
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(invitee.Client, "/api/social/bans", new { userId = inviter.Id.Value }));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(invitee.Client, $"/api/social/bans/{inviter.Id.Value}"));
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(inviter.Client, $"/api/rooms/{roomId}/invitations", new { userId = invitee.Id.Value }));

        // The late retry of the old ban event arrives now: the same fact, so the same version (ADR-0040).
        var original = Events.Of<UserBanned>().Last(x => x.BannedBy == invitee.Id && x.BannedUser == inviter.Id);
        await fx.Factory.Services.PublishFromSocialAsync(original with { EventId = Guid.CreateVersion7() });

        var pending = await JsonAsync(await GetAsync(invitee.Client, "/api/rooms/invitations"));
        Assert.Contains(pending.EnumerateArray(), i => i.GetProperty("roomId").GetGuid() == roomId);

        // While a ban stands, a new ban event (a new event id) withdraws the invitation.
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(invitee.Client, "/api/social/bans", new { userId = inviter.Id.Value }));
        var after = await JsonAsync(await GetAsync(invitee.Client, "/api/rooms/invitations"));
        Assert.DoesNotContain(after.EnumerateArray(), i => i.GetProperty("roomId").GetGuid() == roomId);
    }

    [Fact]
    public async Task INV97_a_replayed_UserBanned_is_applied_once_by_the_invitation_withdrawal()
    {
        using var inviter = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        var created = await PostAsync(inviter.Client, "/api/rooms", new { name = $"replay-{Guid.NewGuid():N}"[..20], description = "", visibility = "private" });
        AssertStatus(HttpStatusCode.Created, created);
        var roomId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(inviter.Client, $"/api/rooms/{roomId}/invitations", new { userId = invitee.Id.Value }));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(invitee.Client, "/api/social/bans", new { userId = inviter.Id.Value }));
        var e = Events.Of<UserBanned>().Last(x => x.BannedBy == invitee.Id && x.BannedUser == inviter.Id);
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.inbox_messages WHERE event_id = $1", e.EventId));

        // A row that appears after the first delivery survives a duplicate delivery of the same event.
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_invitations (id, room_id, invitee_id, inviter_id, created_at) VALUES ($1, $2, $3, $4, now())",
            Guid.CreateVersion7(), roomId, invitee.Id.Value, inviter.Id.Value);
        await fx.ExecuteAsync(
            "UPDATE social.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            e.EventId, DateTimeOffset.UtcNow.AddMinutes(-1));
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<ChatServer.Shared.Outbox.IOutboxProcessor>()
                .Single(p => p.Schema == "social").ProcessDueAsync(Ct);
        }

        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.room_invitations WHERE room_id = $1 AND invitee_id = $2", roomId, invitee.Id.Value));
    }

    [Fact]
    public async Task INV68_stale_RoomMemberRemoved_does_not_unsubscribe_rejoined_member()
    {
        var owner = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var roomId = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            roomId, "room-" + roomId.ToString("N"), owner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", roomId, owner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", roomId, member);
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", Guid.CreateVersion7(), roomId);

        var notifier = new RecordingNotifier();
        using var host = fx.Isolated(new ManualClock(), inline: true, s =>
        {
            s.RemoveAll<IRealtimeNotifier>();
            s.AddSingleton<IRealtimeNotifier>(notifier);
        });
        var removed = new RoomMemberRemoved(new RoomId(roomId), new UserId(member), RemovedBy: null, Banned: false);

        // The member is a member again when the late retry runs: the live subscription stays.
        await host.Services.PublishFromRoomsAsync(removed);
        Assert.Equal(0, notifier.Removals);

        // Truly gone: the same kind of event drops the subscription.
        await fx.ExecuteAsync("DELETE FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, member);
        await host.Services.PublishFromRoomsAsync(new RoomMemberRemoved(new RoomId(roomId), new UserId(member), RemovedBy: null, Banned: false));
        Assert.Equal(1, notifier.Removals);
    }

    // ---- ADR-0040: the guards are version fences applied inside the handler's own transaction ------------------

    [Fact]
    public async Task INV41_INV97_a_ban_lifted_before_first_delivery_withdraws_the_invitation_pending_at_ban_time_and_keeps_a_later_one()
    {
        var clock = new ManualClock();
        var w = await SeedPairAsync(clock);
        var banAt = clock.GetUtcNow().AddMinutes(-30);
        await InviteAsync(w.PendingRoom, w, banAt.AddMinutes(-10)); // pending when the ban was made
        // The ban was lifted and a new invitation made before the event was ever delivered.
        await InviteAsync(w.LaterRoom, w, banAt.AddMinutes(10));

        using var host = fx.Isolated(clock, inline: true);
        var ban = new UserBanned(w.Invitee, w.Inviter) { OccurredAt = banAt };
        await host.Services.PublishFromSocialAsync(ban);

        Assert.Equal(0L, await InvitationsAsync(w.PendingRoom));
        Assert.Equal(1L, await InvitationsAsync(w.LaterRoom));

        // A replay (same event id) finds the inbox marker and changes nothing, even for an invitation made since (INV-97).
        await InviteAsync(w.ThirdRoom, w, banAt.AddMinutes(-5));
        await fx.ExecuteAsync(
            "UPDATE social.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            ban.EventId, clock.GetUtcNow().AddMinutes(-1));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<ChatServer.Shared.Outbox.IOutboxProcessor>().Single(p => p.Schema == "social").ProcessDueAsync(Ct);
        }

        Assert.Equal(1L, await InvitationsAsync(w.ThirdRoom));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.inbox_messages WHERE event_id = $1", ban.EventId));
    }

    [Fact]
    public async Task INV41_a_ban_lifted_and_a_new_invitation_made_between_the_check_and_the_withdrawal_survives()
    {
        var clock = new ManualClock();
        var w = await SeedPairAsync(clock);
        var banAt = clock.GetUtcNow().AddMinutes(-30);
        await InviteAsync(w.PendingRoom, w, banAt.AddMinutes(-10));
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, $3)", w.Invitee.Value, w.Inviter.Value, banAt);

        // Gate: the ban stands when the handler asks. Before it acts, the ban is lifted and a new invitation is made.
        using var host = fx.Isolated(clock, inline: true, s => Decorate<IDirectChatPolicy>(s, (inner, _) => new GatedDirectChatPolicy(inner, async () =>
        {
            clock.Advance(TimeSpan.FromMinutes(5));
            await fx.ExecuteAsync("DELETE FROM social.user_bans WHERE banner_id = $1 AND banned_id = $2", w.Invitee.Value, w.Inviter.Value);
            await InviteAsync(w.LaterRoom, w, clock.GetUtcNow());
        })));

        await host.Services.PublishFromSocialAsync(new UserBanned(w.Invitee, w.Inviter) { OccurredAt = banAt });

        Assert.Equal(0L, await InvitationsAsync(w.PendingRoom)); // pending at ban time: withdrawn
        Assert.Equal(1L, await InvitationsAsync(w.LaterRoom)); // made after the lift: not undone by the stale check
    }

    [Fact]
    public async Task INV41_a_ban_that_still_stands_also_withdraws_an_invitation_that_slipped_in_after_it()
    {
        var clock = new ManualClock();
        var w = await SeedPairAsync(clock);
        var banAt = clock.GetUtcNow().AddMinutes(-30);
        await InviteAsync(w.PendingRoom, w, banAt.AddMinutes(5)); // passed its own ban check before the ban committed
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, $3)", w.Invitee.Value, w.Inviter.Value, banAt);

        using var host = fx.Isolated(clock, inline: true);
        await host.Services.PublishFromSocialAsync(new UserBanned(w.Invitee, w.Inviter) { OccurredAt = banAt });

        Assert.Equal(0L, await InvitationsAsync(w.PendingRoom));
    }

    [Fact]
    public async Task INV68_a_stale_RoomMemberRemoved_for_an_earlier_membership_is_skipped_by_version()
    {
        var clock = new ManualClock();
        var w = await SeedRoomAsync(clock);
        var first = clock.GetUtcNow().AddHours(-2);
        var second = clock.GetUtcNow().AddHours(-1);
        await JoinAsync(w, second); // the member left after `first` and rejoined: the membership is now `second`
        var subscriptions = new ConversationSubscriptions();
        subscriptions.Add("tab", w.User, w.Conversation, second);

        using var host = fx.Isolated(clock, inline: true, s =>
        {
            s.RemoveAll<ConversationSubscriptions>();
            s.AddSingleton(subscriptions);
        });

        // The handler sees a later membership and does nothing.
        await host.Services.PublishFromRoomsAsync(Removed(w, first));
        Assert.Equal(["tab"], subscriptions.ConnectionsOf(w.User, w.Conversation));

        // With no membership row at all (so the old "does the user hold a role" check would let the event through), the
        // tab's own version still protects it: it was granted under a later membership than the one that ended.
        await fx.ExecuteAsync("DELETE FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", w.RoomId.Value, w.User.Value);
        await host.Services.PublishFromRoomsAsync(Removed(w, first));
        Assert.Equal(["tab"], subscriptions.ConnectionsOf(w.User, w.Conversation));

        // The event for the membership the tab was granted under: that one really ended, so the tab goes.
        await host.Services.PublishFromRoomsAsync(Removed(w, second));
        Assert.Empty(subscriptions.ConnectionsOf(w.User, w.Conversation));
    }

    [Fact]
    public async Task INV68_a_rejoin_between_the_check_and_the_removal_keeps_the_subscription_the_new_membership_made()
    {
        var clock = new ManualClock();
        var w = await SeedRoomAsync(clock);
        var first = clock.GetUtcNow().AddHours(-2);
        var second = clock.GetUtcNow().AddHours(-1);
        var subscriptions = new ConversationSubscriptions();
        subscriptions.Add("old-tab", w.User, w.Conversation, first); // from before the removal; the event may drop it

        // Gate: the member is gone when the handler checks (so the event is not skipped). Before it acts, the user rejoins
        // and a tab subscribes under the new membership.
        using var host = fx.Isolated(clock, inline: true, s =>
        {
            s.RemoveAll<ConversationSubscriptions>();
            s.AddSingleton(subscriptions);
            Decorate<IRoomAccessQuery>(s, (inner, _) => new GatedRoomAccessQuery(inner, async () =>
            {
                await JoinAsync(w, second);
                subscriptions.Add("new-tab", w.User, w.Conversation, second);
            }));
        });

        await host.Services.PublishFromRoomsAsync(Removed(w, first));

        Assert.Equal(["new-tab"], subscriptions.ConnectionsOf(w.User, w.Conversation)); // the latest change (the rejoin) wins
    }

    [Fact]
    public async Task INV97_INV68_a_replayed_RoomMemberRemoved_does_not_drop_a_subscription_made_since()
    {
        var clock = new ManualClock();
        var w = await SeedRoomAsync(clock);
        var first = clock.GetUtcNow().AddHours(-2);
        var second = clock.GetUtcNow().AddHours(-1);
        var subscriptions = new ConversationSubscriptions();
        subscriptions.Add("old-tab", w.User, w.Conversation, first);

        using var host = fx.Isolated(clock, inline: true, s =>
        {
            s.RemoveAll<ConversationSubscriptions>();
            s.AddSingleton(subscriptions);
        });
        var removed = Removed(w, first);
        await host.Services.PublishFromRoomsAsync(removed);
        Assert.Empty(subscriptions.ConnectionsOf(w.User, w.Conversation));

        // The user rejoined and subscribed, then left again (no membership row, so only the tab's version can protect it);
        // the outbox delivers the very same event again.
        subscriptions.Add("new-tab", w.User, w.Conversation, second);
        await fx.ExecuteAsync(
            "UPDATE rooms.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            removed.EventId, clock.GetUtcNow().AddMinutes(-1));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<ChatServer.Shared.Outbox.IOutboxProcessor>().Single(p => p.Schema == "rooms").ProcessDueAsync(Ct);
        }

        Assert.Equal(["new-tab"], subscriptions.ConnectionsOf(w.User, w.Conversation));
    }

    [Fact]
    public async Task INV68_the_removal_events_of_a_leave_and_a_ban_carry_the_version_of_the_membership_they_end()
    {
        using var owner = await _host.NewUserAsync();
        using var leaver = await _host.NewUserAsync();
        using var banned = await _host.NewUserAsync();
        var created = await PostAsync(owner.Client, "/api/rooms", new { name = UniqueName("ver"), description = "", visibility = "public" });
        var roomId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(leaver.Client, $"/api/rooms/{roomId}/join"));
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(banned.Client, $"/api/rooms/{roomId}/join"));
        var joinedLeaver = await JoinedAtAsync(roomId, leaver.Id);
        var joinedBanned = await JoinedAtAsync(roomId, banned.Id);

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(leaver.Client, $"/api/rooms/{roomId}/leave"));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{banned.Id.Value}"));

        Assert.Equal(joinedLeaver, Events.Of<RoomMemberRemoved>().Single(e => e.RoomId.Value == roomId && e.UserId == leaver.Id).MembershipVersion);
        Assert.Equal(joinedBanned, Events.Of<RoomMemberRemoved>().Single(e => e.RoomId.Value == roomId && e.UserId == banned.Id).MembershipVersion);
    }

    [Fact]
    public async Task INV68_the_removal_events_of_a_room_delete_a_user_delete_and_the_sweep_carry_the_version()
    {
        var at = new DateTimeOffset(DateTime.UtcNow.AddHours(-3).Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, TimeSpan.Zero);

        // RoomsService.DeleteAsync: every member's event carries that member's own JoinedAt.
        using var owner = await _host.NewUserAsync();
        using var guest = await _host.NewUserAsync();
        var created = await PostAsync(owner.Client, "/api/rooms", new { name = UniqueName("del"), description = "", visibility = "public" });
        var deletedRoom = (await JsonAsync(created)).GetProperty("id").GetGuid();
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(guest.Client, $"/api/rooms/{deletedRoom}/join"));
        var (ownerJoined, guestJoined) = (await JoinedAtAsync(deletedRoom, owner.Id), await JoinedAtAsync(deletedRoom, guest.Id));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{deletedRoom}"));
        Assert.Equal(ownerJoined, VersionOf(deletedRoom, owner.Id));
        Assert.Equal(guestJoined, VersionOf(deletedRoom, guest.Id));

        // UserDeletedHandler: the members of a room the deleted user owned, and the deleted user's own membership elsewhere.
        using var otherUser = await _host.NewUserAsync(); // a real account: the sweep must not read the owner as deleted
        var (gone, member, other) = (UserId.New(), UserId.New(), otherUser.Id);
        var owned = await SeedPlainRoomAsync(gone.Value);
        var elsewhere = await SeedPlainRoomAsync(other.Value);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, $3)", owned, member.Value, at);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, $3)", elsewhere, gone.Value, at.AddMinutes(1));
        await SocialRoomsHost.WithScopeAsync(async sp =>
        {
            await sp.PublishFromIdentityAsync(new UserDeleted(gone));
            return 0;
        });
        Assert.Equal(at, VersionOf(owned, member));
        Assert.Equal(at.AddMinutes(1), VersionOf(elsewhere, gone));

        // DeletedUserSweep: a ghost member that committed after the handler ran.
        var ghost = (await fx.CreateUserWithSessionAsync()).UserId;
        await fx.ExecuteAsync("DELETE FROM identity.users WHERE id = $1", ghost);
        var swept = await SeedPlainRoomAsync(other.Value);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, $3)", swept, ghost, at.AddMinutes(2));
        await SocialRoomsHost.WithScopeAsync(async sp =>
        {
            foreach (var sweep in sp.GetServices<ChatServer.Shared.Sweeps.IDeletedUserSweep>())
            {
                await sweep.SweepAsync(Ct);
            }

            return 0;
        });
        Assert.Equal(at.AddMinutes(2), VersionOf(swept, new UserId(ghost)));
    }

    private static DateTimeOffset? VersionOf(Guid roomId, UserId user)
        => Events.Of<RoomMemberRemoved>().Single(e => e.RoomId.Value == roomId && e.UserId == user).MembershipVersion;

    private async Task<Guid> SeedPlainRoomAsync(Guid owner)
    {
        var room = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            room, "plain-" + room.ToString("N")[^12..], owner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", room, owner);
        return room;
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private sealed record PairWorld(UserId Inviter, UserId Invitee, Guid PendingRoom, Guid LaterRoom, Guid ThirdRoom);

    private sealed record RoomWorld(RoomId RoomId, UserId User, ConversationId Conversation);

    /// <summary>Two users and three rooms the inviter owns (the database has no foreign keys to users, so ids are enough).</summary>
    private async Task<PairWorld> SeedPairAsync(ManualClock clock)
    {
        var w = new PairWorld(UserId.New(), UserId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var room in new[] { w.PendingRoom, w.LaterRoom, w.ThirdRoom })
        {
            await fx.ExecuteAsync(
                "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 2, $3, $4)",
                room, "room-" + room.ToString("N"), w.Inviter.Value, clock.GetUtcNow());
        }

        return w;
    }

    private Task InviteAsync(Guid roomId, PairWorld w, DateTimeOffset createdAt)
        => fx.ExecuteAsync(
            "INSERT INTO rooms.room_invitations (id, room_id, invitee_id, inviter_id, created_at) VALUES ($1, $2, $3, $4, $5)",
            Guid.CreateVersion7(), roomId, w.Invitee.Value, w.Inviter.Value, createdAt);

    private Task<long> InvitationsAsync(Guid roomId)
        => fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_invitations WHERE room_id = $1", roomId);

    /// <summary>A public room with a conversation and a user who is not (or no longer) a member.</summary>
    private async Task<RoomWorld> SeedRoomAsync(ManualClock clock)
    {
        var (room, user, conversation) = (RoomId.New(), UserId.New(), ConversationId.New());
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, $4)",
            room.Value, "room-" + room.Value.ToString("N"), Guid.CreateVersion7(), clock.GetUtcNow());
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, $3)", conversation.Value, room.Value, clock.GetUtcNow());
        return new RoomWorld(room, user, conversation);
    }

    private Task JoinAsync(RoomWorld w, DateTimeOffset joinedAt)
        => fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, $3)", w.RoomId.Value, w.User.Value, joinedAt);

    private static RoomMemberRemoved Removed(RoomWorld w, DateTimeOffset endedMembership)
        => new(w.RoomId, w.User, RemovedBy: null, Banned: false, endedMembership);

    private async Task<DateTimeOffset> JoinedAtAsync(Guid roomId, UserId user)
        => new(DateTime.SpecifyKind(
            await fx.ScalarAsync<DateTime>("SELECT joined_at FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, user.Value),
            DateTimeKind.Utc));

    private static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap)
        where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(original);
        services.AddScoped(sp => wrap(
            (T)(original.ImplementationType is { } type ? ActivatorUtilities.CreateInstance(sp, type) : original.ImplementationFactory!(sp)), sp));
    }

    private sealed class GatedDirectChatPolicy(IDirectChatPolicy inner, Func<Task> betweenCheckAndAction) : IDirectChatPolicy
    {
        public async Task<DirectChatState> GetStateAsync(UserId a, UserId b, CancellationToken cancellationToken)
        {
            var state = await inner.GetStateAsync(a, b, cancellationToken);
            await betweenCheckAndAction();
            return state;
        }

        public Task<IReadOnlyDictionary<UserId, DirectChatStanding>> GetStandingsAsync(
            UserId viewer, IReadOnlyCollection<UserId> peers, CancellationToken cancellationToken)
            => inner.GetStandingsAsync(viewer, peers, cancellationToken);
    }

    private sealed class GatedRoomAccessQuery(IRoomAccessQuery inner, Func<Task> betweenCheckAndAction) : IRoomAccessQuery
    {
        public Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken) => inner.GetRoleAsync(roomId, userId, cancellationToken);

        public Task<IReadOnlyList<RoomId>> GetRoomsOfAsync(UserId userId, CancellationToken cancellationToken) => inner.GetRoomsOfAsync(userId, cancellationToken);

        public Task<bool> ExistsAsync(RoomId roomId, CancellationToken cancellationToken) => inner.ExistsAsync(roomId, cancellationToken);

        public async Task<DateTimeOffset?> GetMembershipVersionAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken)
        {
            var version = await inner.GetMembershipVersionAsync(roomId, userId, cancellationToken);
            await betweenCheckAndAction();
            return version;
        }
    }

    private sealed class RecordingNotifier : IRealtimeNotifier
    {
        private int _removals;

        public int Removals => Volatile.Read(ref _removals);

        public Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, DateTimeOffset? membershipVersion, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _removals);
            return Task.CompletedTask;
        }

        public Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToUsersNotInConversationAsync(ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
