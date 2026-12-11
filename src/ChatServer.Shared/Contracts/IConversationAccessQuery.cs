using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Implemented by Messaging. The single authority on whether a user may read or write a conversation;
/// Attachments and the SignalR hub ask it before every download / group join.
/// </summary>
public interface IConversationAccessQuery
{
    Task<ConversationAccess> GetAccessAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken);

    /// <summary>
    /// The access together with the version of the membership that grants it (ADR-0040), read as one answer. The hub tags a
    /// subscription with the version so a stale removal can tell it from one granted by a later membership. A conversation
    /// without memberships (a personal dialog) has no version. The default implementation knows no version.
    /// </summary>
    async Task<ConversationGrant> GetGrantAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
        => new(await GetAccessAsync(conversationId, userId, cancellationToken), null);
}

/// <summary>An access decision and the version of the room membership behind it (null for a personal dialog).</summary>
public readonly record struct ConversationGrant(ConversationAccess Access, DateTimeOffset? MembershipVersion)
{
    /// <summary>The zero value, which fails closed (INV-52).</summary>
    public static ConversationGrant Denied => new(ConversationAccess.Denied, null);
}
