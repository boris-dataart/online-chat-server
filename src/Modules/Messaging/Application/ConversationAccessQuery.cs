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
        => (await GetGrantAsync(conversationId, userId, cancellationToken)).Access;

    /// <summary>
    /// The one decision behind both members of the contract. For a room the access and the membership version come from a
    /// single reading of the membership (null version = not a member, so denied), so a subscription never carries a version
    /// that was not checked together with its access (ADR-0040).
    /// </summary>
    public async Task<ConversationGrant> GetGrantAsync(
        ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
    {
        var conversation = await db.Conversations.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == conversationId.Value, cancellationToken);

        if (conversation is null)
        {
            return ConversationGrant.Denied;
        }

        return conversation.Kind switch
        {
            ConversationKind.Room => await RoomGrantAsync(conversation, userId, cancellationToken),
            ConversationKind.Direct => new ConversationGrant(await DirectAccessAsync(conversation, userId, cancellationToken), null),
            _ => ConversationGrant.Denied,
        };
    }

    private async Task<ConversationGrant> RoomGrantAsync(Conversation conversation, UserId userId, CancellationToken ct)
    {
        if (conversation.RoomId is not { } roomId)
        {
            return ConversationGrant.Denied;
        }

        // Null exactly when the role would be None (not a member, banned, no such room): fail closed.
        return await rooms.GetMembershipVersionAsync(new RoomId(roomId), userId, ct) is { } version
            ? new ConversationGrant(ConversationAccess.ReadWrite, version)
            : ConversationGrant.Denied;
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
