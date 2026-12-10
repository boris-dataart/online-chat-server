using ChatServer.Host.Realtime;
using ChatServer.Modules.Identity;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace ChatServer.Host.Hubs;

/// <summary>
/// The single realtime endpoint (ADR-0004). One connection = one browser tab.
/// Lifecycle feeds Presence; conversation subscriptions are gated by <see cref="IConversationAccessQuery"/>,
/// which fails closed.
/// </summary>
[Authorize(AuthenticationSchemes = SessionAuthentication.Scheme)]
internal sealed class ChatHub(
    IPresenceTracker presence,
    IConversationAccessQuery access,
    ConversationSubscriptions subscriptions,
    ILogger<ChatHub> logger) : Hub
{
    public const string Path = "/hubs/chat";

    public override async Task OnConnectedAsync()
    {
        var userId = CurrentUser();
        presence.TabConnected(userId, Context.ConnectionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeGroups.User(userId));
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.RemoveConnection(Context.ConnectionId);
        presence.TabDisconnected(CurrentUser(), Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Called by the client on user interaction (throttled client-side) to keep this tab "active".</summary>
    public Task ReportActivity()
    {
        presence.TabActivity(CurrentUser(), Context.ConnectionId);
        return Task.CompletedTask;
    }

    public async Task JoinConversation(Guid conversationId)
    {
        var id = new ConversationId(conversationId);
        var level = await access.GetAccessOrDenyAsync(id, CurrentUser(), logger, Context.ConnectionAborted);
        if (level == ConversationAccess.Denied)
        {
            throw new HubException("Conversation not found.");
        }

        // Track first, join second, re-check third: a removal racing this join either sees the tracked connection
        // and removes it, or the re-check below denies and undoes the join (INV-68).
        var user = CurrentUser();
        subscriptions.Add(Context.ConnectionId, user, id);
        await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeGroups.Conversation(id));

        var again = await access.GetAccessOrDenyAsync(id, user, logger, Context.ConnectionAborted);
        if (again == ConversationAccess.Denied)
        {
            subscriptions.Remove(Context.ConnectionId, id);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, RealtimeGroups.Conversation(id));
            throw new HubException("Conversation not found.");
        }

        if (Context.ConnectionAborted.IsCancellationRequested)
        {
            subscriptions.RemoveConnection(Context.ConnectionId); // disconnected mid-join: do not leak the entry
        }
    }

    public Task LeaveConversation(Guid conversationId)
    {
        var id = new ConversationId(conversationId);
        subscriptions.Remove(Context.ConnectionId, id);
        return Groups.RemoveFromGroupAsync(Context.ConnectionId, RealtimeGroups.Conversation(id));
    }

    private UserId CurrentUser()
        => Context.User?.GetUserId() ?? throw new HubException("Not authenticated.");
}
