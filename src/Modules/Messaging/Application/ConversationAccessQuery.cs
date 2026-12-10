using ChatServer.Modules.Messaging.Domain;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// Room conversations: current, non-banned members only (INV-68).
/// Direct conversations: only the two participants; writable only while the pair are friends and
/// unbanned, otherwise read-only (INV-41, INV-42).
/// </summary>
internal sealed class ConversationAccessQuery(
    MessagingDbContext db,
    IRoomAccessQuery rooms,
    IDirectChatPolicy directChats) : IConversationAccessQuery
{
    public async Task<ConversationAccess> GetAccessAsync(
        ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
    {
        var conversation = await db.Conversations.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == conversationId.Value, cancellationToken);

        if (conversation is null)
        {
            return ConversationAccess.Denied;
        }

        return conversation.Kind switch
        {
            ConversationKind.Room => await RoomAccessAsync(conversation, userId, cancellationToken),
            ConversationKind.Direct => await DirectAccessAsync(conversation, userId, cancellationToken),
            _ => ConversationAccess.Denied,
        };
    }

    private async Task<ConversationAccess> RoomAccessAsync(Conversation conversation, UserId userId, CancellationToken ct)
    {
        if (conversation.RoomId is not { } roomId)
        {
            return ConversationAccess.Denied;
        }

        var role = await rooms.GetRoleAsync(new RoomId(roomId), userId, ct);
        return role == RoomRole.None ? ConversationAccess.Denied : ConversationAccess.ReadWrite;
    }

    private async Task<ConversationAccess> DirectAccessAsync(Conversation conversation, UserId userId, CancellationToken ct)
    {
        if (!conversation.IsDirectParticipant(userId.Value)
            || conversation.DirectUserLowId is not { } low
            || conversation.DirectUserHighId is not { } high)
        {
            return ConversationAccess.Denied;
        }

        var other = new UserId(userId.Value == low ? high : low);
        var state = await directChats.GetStateAsync(userId, other, ct);
        return state switch
        {
            DirectChatState.Active => ConversationAccess.ReadWrite,
            DirectChatState.Frozen => ConversationAccess.ReadOnly,
            DirectChatState.NotFriends => ConversationAccess.ReadOnly,
            _ => ConversationAccess.Denied,
        };
    }
}
