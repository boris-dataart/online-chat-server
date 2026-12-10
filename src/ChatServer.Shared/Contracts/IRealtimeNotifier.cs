using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Push seam from modules to connected clients. Implemented in Host on top of the SignalR hub
/// so that modules never depend on SignalR types (ADR-0004).
/// </summary>
public interface IRealtimeNotifier
{
    /// <summary>Every open tab of one user (group <c>user:{id}</c>).</summary>
    Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken);

    /// <summary>Every open tab of several users, e.g. presence fan-out to friends and co-members.</summary>
    Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken);

    /// <summary>Everyone currently subscribed to a conversation (group <c>conversation:{id}</c>).</summary>
    Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken);
}

public static class RealtimeGroups
{
    public static string User(UserId id) => $"user:{id}";

    public static string Conversation(ConversationId id) => $"conversation:{id}";
}
