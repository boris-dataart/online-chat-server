using ChatServer.Host.Realtime;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>
/// ADR-0040 on the real hub: a join and a removal both change a tab's tag and its SignalR group membership, one tab at a time
/// under the tab's lock, so no interleaving leaves a tab in the group that no check covered, or drops one that must stay.
/// Each test holds the lock to freeze the removal between its selection and its group call, which is the interleaving that matters.
/// </summary>
public sealed class HubSubscriptionFenceTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(700);

    private readonly World _w = new(fx);

    private sealed record Joined(TestUser Member, ConversationId Conversation, DateTimeOffset Version, HubConnection Connection, Task<System.Text.Json.JsonElement> Ping);

    private async Task<Joined> JoinedMemberAsync()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var version = new DateTimeOffset(DateTime.SpecifyKind(
            await fx.ScalarAsync<DateTime>("SELECT joined_at FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, member.Id), DateTimeKind.Utc));

        var connection = _w.Connect(member);
        var ping = Subscribe.To(connection, "Ping");
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("JoinConversation", room.Id, Ct);
        return new Joined(member, new ConversationId(room.Id), version, connection, ping);
    }

    private static async Task PingAsync(IServiceProvider services, ConversationId conversation)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>().ToConversationAsync(conversation, "Ping", new { ok = true }, Ct);
    }

    private static async Task RemoveAsync(IServiceProvider services, Joined j, DateTimeOffset ended)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>()
            .RemoveUserFromConversationAsync(j.Conversation, new UserId(j.Member.Id), ended, Ct);
    }

    [Fact]
    public async Task INV68_a_rejoin_that_re_tags_a_selected_tab_keeps_it_in_the_group()
    {
        var j = await JoinedMemberAsync();
        await using var _ = j.Connection;
        var subscriptions = fx.Factory.Services.GetRequiredService<ConversationSubscriptions>();
        var user = new UserId(j.Member.Id);

        // The removal of the membership the tab was granted under has selected it and waits for the tab's lock ...
        var held = await subscriptions.LockAsync(j.Connection.ConnectionId!, new UserId(j.Member.Id), Ct);
        var removal = RemoveAsync(fx.Factory.Services, j, j.Version);
        Assert.False(removal.IsCompleted);

        // ... while a join re-validates the tab under a later membership.
        subscriptions.Add(j.Connection.ConnectionId!, user, j.Conversation, j.Version.AddHours(1));
        held.Dispose();
        await removal;

        Assert.Equal([j.Connection.ConnectionId!], subscriptions.ConnectionsOf(user, j.Conversation));
        await PingAsync(fx.Factory.Services, j.Conversation);
        await World.NextAsync(j.Ping, Limits.MessageDeliveryBudget); // still in the SignalR group
    }

    [Fact]
    public async Task INV68_a_put_back_racing_a_later_removal_does_not_resurrect_the_tab()
    {
        var j = await JoinedMemberAsync();
        await using var _ = j.Connection;
        var subscriptions = fx.Factory.Services.GetRequiredService<ConversationSubscriptions>();
        var user = new UserId(j.Member.Id);

        // Two removals select the tab; before either acts, a join re-tags it under the later membership.
        var held = await subscriptions.LockAsync(j.Connection.ConnectionId!, new UserId(j.Member.Id), Ct);
        var older = RemoveAsync(fx.Factory.Services, j, j.Version);
        var later = RemoveAsync(fx.Factory.Services, j, j.Version.AddHours(1));
        subscriptions.Add(j.Connection.ConnectionId!, user, j.Conversation, j.Version.AddHours(1));
        held.Dispose();
        await Task.WhenAll(older, later);

        // The later membership ended too, so the tab is gone, whichever removal ran first: nothing adds it back.
        Assert.Empty(subscriptions.ConnectionsOf(user, j.Conversation));
        await PingAsync(fx.Factory.Services, j.Conversation);
        Assert.True(await World.ReceivesNothingAsync(j.Ping, Quiet), "the tab was put back into the group");
    }

    [Fact]
    public async Task INV68_a_removal_skips_a_tab_that_left_meanwhile()
    {
        var j = await JoinedMemberAsync();
        await using var _ = j.Connection;
        var subscriptions = fx.Factory.Services.GetRequiredService<ConversationSubscriptions>();

        // The removal has selected the tab and waits for its lock; the tab leaves (the hub call waits for the lock too).
        var held = await subscriptions.LockAsync(j.Connection.ConnectionId!, new UserId(j.Member.Id), Ct);
        var removal = RemoveAsync(fx.Factory.Services, j, j.Version);
        var leave = j.Connection.InvokeAsync("LeaveConversation", j.Conversation.Value, Ct);
        held.Dispose();
        await Task.WhenAll(removal, leave);

        Assert.Empty(subscriptions.ConnectionsIn(j.Conversation));
        await PingAsync(fx.Factory.Services, j.Conversation);
        Assert.True(await World.ReceivesNothingAsync(j.Ping, Quiet), "the tab is still in the SignalR group");
    }

    // ---- the join itself ---------------------------------------------------------------------------------------

    [Fact]
    public async Task INV68_a_leave_during_the_hub_re_tag_does_not_leave_the_tab_in_the_group()
    {
        // The membership changes twice while the join runs: granted under v1, re-checked as v2 (so the tab is joined again under
        // v2), and the member is gone at the next check. The last group call must be undone, not left behind.
        var (v1, v2) = (DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1));
        var access = new ScriptedGrants(
            new ConversationGrant(ConversationAccess.ReadWrite, v1),
            new ConversationGrant(ConversationAccess.ReadWrite, v2),
            ConversationGrant.Denied);
        using var host = fx.Isolated(new ManualClock(), inline: true, s => Script(s, access));
        var w = new World(fx, host);
        var member = await w.UserAsync();
        var conversation = ConversationId.New();

        await using var connection = w.Connect(member);
        var ping = Subscribe.To(connection, "Ping");
        await connection.StartAsync(Ct);
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("JoinConversation", conversation.Value, Ct));

        Assert.Equal(3, access.Reads);
        Assert.Empty(host.Services.GetRequiredService<ConversationSubscriptions>().ConnectionsIn(conversation));
        await PingAsync(host.Services, conversation);
        Assert.True(await World.ReceivesNothingAsync(ping, Quiet), "the tab was left in the group of a conversation it may not read");
    }

    [Fact]
    public async Task INV68_a_join_whose_membership_changed_under_it_ends_joined_under_the_latest_version()
    {
        var (v1, v2) = (DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1));
        var access = new ScriptedGrants(
            new ConversationGrant(ConversationAccess.ReadWrite, v1),
            new ConversationGrant(ConversationAccess.ReadWrite, v2),
            new ConversationGrant(ConversationAccess.ReadWrite, v2));
        using var host = fx.Isolated(new ManualClock(), inline: true, s => Script(s, access));
        var w = new World(fx, host);
        var member = await w.UserAsync();
        var conversation = ConversationId.New();

        await using var connection = w.Connect(member);
        var ping = Subscribe.To(connection, "Ping");
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("JoinConversation", conversation.Value, Ct);

        var subscriptions = host.Services.GetRequiredService<ConversationSubscriptions>();
        Assert.Equal(3, access.Reads);
        Assert.True(subscriptions.IsCovered(connection.ConnectionId!, conversation, v2));
        Assert.False(subscriptions.IsCovered(connection.ConnectionId!, conversation, v1)); // tagged v2, not v1: the old membership's removal leaves it
        await PingAsync(host.Services, conversation);
        await World.NextAsync(ping, Limits.MessageDeliveryBudget);
    }

    [Fact]
    public async Task INV68_a_join_whose_membership_never_settles_gives_up_and_leaves_nothing_behind()
    {
        var t = DateTimeOffset.UtcNow.AddHours(-5);
        var access = new ScriptedGrants(Enumerable.Range(0, 10).Select(i => new ConversationGrant(ConversationAccess.ReadWrite, t.AddMinutes(i))).ToArray());
        using var host = fx.Isolated(new ManualClock(), inline: true, s => Script(s, access));
        var w = new World(fx, host);
        var member = await w.UserAsync();
        var conversation = ConversationId.New();

        await using var connection = w.Connect(member);
        var ping = Subscribe.To(connection, "Ping");
        await connection.StartAsync(Ct);
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("JoinConversation", conversation.Value, Ct));

        Assert.Equal(4, access.Reads); // the first read and one re-check per attempt, three attempts: the bound is pinned
        Assert.Empty(host.Services.GetRequiredService<ConversationSubscriptions>().ConnectionsIn(conversation));
        await PingAsync(host.Services, conversation);
        Assert.True(await World.ReceivesNothingAsync(ping, Quiet));
    }

    [Fact]
    public async Task INV68_a_failing_group_removal_keeps_the_tab_tracked()
    {
        var group = new FaultingLifetimeManager();
        var access = new ScriptedGrants(
            new ConversationGrant(ConversationAccess.ReadWrite, DateTimeOffset.UtcNow.AddHours(-1)),
            ConversationGrant.Denied);
        using var host = fx.Isolated(new ManualClock(), inline: true, s =>
        {
            Script(s, access);
            s.AddSingleton<HubLifetimeManager<ChatServer.Host.Hubs.ChatHub>>(group);
        });
        var w = new World(fx, host);
        var member = await w.UserAsync();
        var conversation = ConversationId.New();
        var subscriptions = host.Services.GetRequiredService<ConversationSubscriptions>();

        await using var connection = w.Connect(member);
        var ping = Subscribe.To(connection, "Ping");
        await connection.StartAsync(Ct);

        // The join is granted, then denied by its re-check: the undo must take the tab out of the group. That call fails ...
        group.FailRemovals = true;
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("JoinConversation", conversation.Value, Ct));
        // ... so the tab stays tracked, and a later removal can still find it, instead of sitting untracked in the group.
        Assert.Single(subscriptions.ConnectionsIn(conversation));

        // A failing leave keeps it tracked too; the retry that succeeds forgets it.
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("LeaveConversation", conversation.Value, Ct));
        Assert.Single(subscriptions.ConnectionsIn(conversation));
        group.FailRemovals = false;
        await connection.InvokeAsync("LeaveConversation", conversation.Value, Ct);
        Assert.Empty(subscriptions.ConnectionsIn(conversation));
        await PingAsync(host.Services, conversation);
        Assert.True(await World.ReceivesNothingAsync(ping, Quiet));
    }

    [Fact]
    public async Task INV68_a_join_aborted_midway_leaves_no_tab_entry()
    {
        // The re-check waits until the connection is aborted, as a slow database read would, and then observes the abort.
        var access = new ScriptedGrants(
            new ConversationGrant(ConversationAccess.ReadWrite, DateTimeOffset.UtcNow.AddHours(-1)))
        {
            WaitForAbortOnRead = 2,
        };
        using var host = fx.Isolated(new ManualClock(), inline: true, s => Script(s, access));
        var w = new World(fx, host);
        var member = await w.UserAsync();
        var conversation = ConversationId.New();
        var subscriptions = host.Services.GetRequiredService<ConversationSubscriptions>();

        var connection = w.Connect(member);
        await using var _ = connection;
        await connection.StartAsync(Ct);
        var connectionId = connection.ConnectionId!;
        var join = connection.InvokeAsync("JoinConversation", conversation.Value, Ct);
        await access.WaitingForAbort;
        Assert.True(subscriptions.IsTracked(connectionId)); // tagged and joined, waiting for its re-check

        await connection.StopAsync(Ct);
        await Assert.ThrowsAnyAsync<Exception>(() => join);

        // Neither the tab, its subscription nor its lock is left behind, and nothing recreated them after the disconnect.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (subscriptions.IsTracked(connectionId) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
        }

        Assert.False(subscriptions.IsTracked(connectionId));
        Assert.Empty(subscriptions.ConnectionsIn(conversation));
    }

    /// <summary>The default in-process group manager, except that removing a connection from a group can be made to fail.</summary>
    private sealed class FaultingLifetimeManager()
        : DefaultHubLifetimeManager<ChatServer.Host.Hubs.ChatHub>(Microsoft.Extensions.Logging.Abstractions.NullLogger<DefaultHubLifetimeManager<ChatServer.Host.Hubs.ChatHub>>.Instance)
    {
        public volatile bool FailRemovals;

        public override Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
            => FailRemovals ? throw new InvalidOperationException("the group manager is down") : base.RemoveFromGroupAsync(connectionId, groupName, cancellationToken);
    }

    private static void Script(IServiceCollection services, ScriptedGrants access)
    {
        services.RemoveAll<IConversationAccessQuery>();
        services.AddSingleton<IConversationAccessQuery>(access);
    }

    /// <summary>Answers the hub's access checks from a script, in order; the last answer repeats.</summary>
    private sealed class ScriptedGrants(params ConversationGrant[] answers) : IConversationAccessQuery
    {
        private int _reads;
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Reads => Volatile.Read(ref _reads);

        /// <summary>When set, that numbered read blocks until its token is cancelled (the connection aborts) and then throws.</summary>
        public int WaitForAbortOnRead { get; init; }

        public Task WaitingForAbort => _waiting.Task;

        public Task<ConversationAccess> GetAccessAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The hub reads the grant.");

        public async Task<ConversationGrant> GetGrantAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
        {
            var read = Interlocked.Increment(ref _reads);
            if (read == WaitForAbortOnRead)
            {
                _waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return answers[Math.Min(read - 1, answers.Length - 1)];
        }
    }
}
