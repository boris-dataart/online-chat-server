using ChatServer.Host.Hubs;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.SignalR;

namespace ChatServer.Host.Realtime;

/// <summary>Bridges module notifications onto SignalR groups so modules never reference SignalR.</summary>
internal sealed class HubRealtimeNotifier(IHubContext<ChatHub> hub, ConversationSubscriptions subscriptions) : IRealtimeNotifier
{
    public Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken)
        => hub.Clients.Group(RealtimeGroups.User(userId)).SendAsync(eventName, payload, cancellationToken);

    public Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
        => userIds.Count == 0
            ? Task.CompletedTask
            : hub.Clients.Groups([.. userIds.Select(RealtimeGroups.User)]).SendAsync(eventName, payload, cancellationToken);

    public async Task ToUsersNotInConversationAsync(
        ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
    {
        var viewing = subscriptions.ConnectionsByUser(conversationId);
        await ToUsersAsync([.. userIds.Where(u => !viewing.ContainsKey(u))], eventName, payload, cancellationToken);

        // A user who is looking at the conversation in one tab is still told in their other tabs and devices, whose badges only a push can update.
        foreach (var user in userIds.Where(viewing.ContainsKey))
        {
            await hub.Clients.GroupExcept(RealtimeGroups.User(user), viewing[user]).SendAsync(eventName, payload, cancellationToken);
        }
    }

    public Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken)
        => hub.Clients.Group(RealtimeGroups.Conversation(conversationId)).SendAsync(eventName, payload, cancellationToken);

    public Task RemoveUserFromConversationAsync(
        ConversationId conversationId, UserId userId, DateTimeOffset? membershipVersion, CancellationToken cancellationToken)
        => RemoveAsync(conversationId, subscriptions.ConnectionsOf(userId, conversationId, membershipVersion), membershipVersion, cancellationToken);

    public Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken)
        => RemoveAsync(conversationId, subscriptions.ConnectionsIn(conversationId), endedVersion: null, cancellationToken);

    private async Task RemoveAsync(
        ConversationId conversationId, IReadOnlyList<string> connectionIds, DateTimeOffset? endedVersion, CancellationToken cancellationToken)
    {
        var group = RealtimeGroups.Conversation(conversationId);
        foreach (var connectionId in connectionIds)
        {
            // The tab was selected a moment ago; a join may have re-tagged it, or another removal forgotten it, since. Decide again
            // under the tab's lock and act before releasing it: nothing then changes the tag between the decision and the group call,
            // and no step ever has to be put back (ADR-0040).
            using var tab = await subscriptions.TryLockAsync(connectionId, cancellationToken);
            if (tab is null || !subscriptions.IsCovered(connectionId, conversationId, endedVersion))
            {
                continue;
            }

            // Forget the subscription only after SignalR confirmed the removal, so a failure can be retried.
            await hub.Groups.RemoveFromGroupAsync(connectionId, group, cancellationToken);
            subscriptions.Remove(connectionId, conversationId);
        }
    }
}
