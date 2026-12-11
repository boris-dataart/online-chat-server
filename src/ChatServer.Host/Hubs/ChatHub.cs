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

    /// <summary>How often a join re-validates after the membership changed under it before giving up (ADR-0040).</summary>
    private const int MaxJoinAttempts = 3;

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
        var user = CurrentUser();
        var grant = await access.GetGrantOrDenyAsync(id, user, logger, Context.ConnectionAborted);
        if (grant.Access == ConversationAccess.Denied)
        {
            throw new HubException("Conversation not found.");
        }

        // Track first, join second, re-check third (INV-68): a removal racing this join either sees the tracked connection and
        // removes it, or the re-check denies and undoes the join. The subscription is tagged with the membership version it was
        // granted under, so a stale removal of an older membership leaves it alone (ADR-0040). The tag and the group call are
        // one step under the tab's lock, and the loop never ends on a group call that no check followed: if the re-check found a
        // different version (the user rejoined meanwhile), the tab is tracked and joined again under that version and checked again.
        var joined = false;
        var touched = false;
        try
        {
            for (var attempt = 0; attempt < MaxJoinAttempts; attempt++)
            {
                using (await subscriptions.LockAsync(Context.ConnectionId, user, CancellationToken.None))
                {
                    touched = true;
                    subscriptions.Add(Context.ConnectionId, user, id, grant.MembershipVersion);
                    await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeGroups.Conversation(id));
                }

                var again = await access.GetGrantOrDenyAsync(id, user, logger, Context.ConnectionAborted);
                if (again.Access != ConversationAccess.Denied && again.MembershipVersion == grant.MembershipVersion)
                {
                    joined = true;
                    return;
                }

                grant = again;
                if (grant.Access == ConversationAccess.Denied)
                {
                    break;
                }
            }

            throw new HubException("Conversation not found."); // denied by the last check, or the membership kept changing
        }
        finally
        {
            // Any exit but success (a denial, no settling, a fault, the connection aborting mid-check) leaves nothing tracked or joined.
            if (!joined && touched)
            {
                await LeaveGroupAsync(id);
            }

            if (Context.ConnectionAborted.IsCancellationRequested)
            {
                subscriptions.RemoveConnection(Context.ConnectionId); // disconnected mid-join: do not leak the entry or its lock
            }
        }
    }

    public Task LeaveConversation(Guid conversationId) => LeaveGroupAsync(new ConversationId(conversationId));

    /// <summary>
    /// Takes the tab out of the group first and forgets it only once SignalR confirmed that, so a failing group call leaves the
    /// tab tracked and a later removal can still find it (INV-68). Never creates the entry of a connection that is gone.
    /// </summary>
    private async Task LeaveGroupAsync(ConversationId id)
    {
        using var tab = await subscriptions.TryLockAsync(Context.ConnectionId, CancellationToken.None);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, RealtimeGroups.Conversation(id));
        subscriptions.Remove(Context.ConnectionId, id);
    }

    private UserId CurrentUser()
        => Context.User?.GetUserId() ?? throw new HubException("Not authenticated.");
}
