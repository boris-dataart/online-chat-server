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

    /// <summary>
    /// Every open tab of the given users, except the tabs that are subscribed to <paramref name="conversationId"/> (they are
    /// looking at it and are told through the conversation group). A user's other tabs and devices still get it.
    /// </summary>
    Task ToUsersNotInConversationAsync(
        ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken);

    /// <summary>Everyone currently subscribed to a conversation (group <c>conversation:{id}</c>).</summary>
    Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken);

    /// <summary>
    /// Drops every open tab of <paramref name="userId"/> from the conversation group at once, so a user who lost
    /// access stops receiving its messages immediately (INV-68).
    /// </summary>
    Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken);

    /// <summary>
    /// Drops every open tab of every user from the conversation group, for a conversation that no longer exists
    /// (room deleted, INV-68, INV-70).
    /// </summary>
    Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken);
}

public static class RealtimeGroups
{
    public static string User(UserId id) => $"user:{id}";

    public static string Conversation(ConversationId id) => $"conversation:{id}";
}
