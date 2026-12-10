using ChatServer.Host.Hubs;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.SignalR;

namespace ChatServer.Host.Realtime;

/// <summary>Bridges module notifications onto SignalR groups so modules never reference SignalR.</summary>
internal sealed class HubRealtimeNotifier(IHubContext<ChatHub> hub) : IRealtimeNotifier
{
    public Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken)
        => hub.Clients.Group(RealtimeGroups.User(userId)).SendAsync(eventName, payload, cancellationToken);

    public Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
        => userIds.Count == 0
            ? Task.CompletedTask
            : hub.Clients.Groups([.. userIds.Select(RealtimeGroups.User)]).SendAsync(eventName, payload, cancellationToken);

    public Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken)
        => hub.Clients.Group(RealtimeGroups.Conversation(conversationId)).SendAsync(eventName, payload, cancellationToken);
}
