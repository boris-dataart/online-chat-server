using System.Net;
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

        // The late retry of the old ban event arrives now.
        await fx.Factory.Services.PublishFromSocialAsync(new UserBanned(invitee.Id, inviter.Id));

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

    private sealed class RecordingNotifier : IRealtimeNotifier
    {
        private int _removals;

        public int Removals => Volatile.Read(ref _removals);

        public Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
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
