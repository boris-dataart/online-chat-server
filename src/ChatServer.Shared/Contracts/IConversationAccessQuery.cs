using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Implemented by Messaging. The single authority on whether a user may read or write a conversation;
/// Attachments and the SignalR hub ask it before every download / group join.
/// </summary>
public interface IConversationAccessQuery
{
    Task<ConversationAccess> GetAccessAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken);
}
