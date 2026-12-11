using ChatServer.Shared.Contracts;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// <c>Reason</c> says why a read-only personal chat is read-only (<c>blocked</c> by the caller, or <c>no_longer_friends</c>);
/// it is null for rooms, writable chats and a state that could not be read. A ban by the other user reads as <c>no_longer_friends</c>.
/// </summary>
internal sealed record ConversationDto(Guid Id, string Kind, Guid? RoomId, Guid? OtherUserId, string Access, string? Reason = null);

/// <summary>A personal chat that exists but is not with a current friend. <c>Username</c> is "Deleted user" for a removed account (ADR-0029 §1).</summary>
internal sealed record FormerContactDto(Guid ConversationId, Guid UserId, string Username, string Reason);

internal sealed record FormerContactsDto(IReadOnlyList<FormerContactDto> Contacts);

internal sealed record AttachmentDto(Guid Id, string FileName, string ContentType, long SizeBytes, bool IsImage, string? Comment)
{
    public static AttachmentDto From(AttachmentInfo a) => new(a.Id.Value, a.FileName, a.ContentType, a.SizeBytes, a.IsImage, a.Comment);
}

internal sealed record ReplyDto(long Id, Guid AuthorId, string? Text);

internal sealed record MessageDto(
    long Id,
    Guid ConversationId,
    Guid AuthorId,
    string AuthorName,
    string? Text,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    ReplyDto? ReplyTo,
    IReadOnlyList<AttachmentDto> Attachments);

internal sealed record HistoryDto(IReadOnlyList<MessageDto> Messages, long? NextBefore);

/// <summary>One conversation with unread messages. <c>RoomId</c> is set for rooms, <c>OtherUserId</c> for direct chats, so a client can place the badge without opening the conversation.</summary>
internal sealed record UnreadItemDto(Guid ConversationId, int Count, string Kind, Guid? RoomId, Guid? OtherUserId);

internal sealed record UnreadDto(IReadOnlyList<UnreadItemDto> Conversations);

internal sealed record MessageDeletedPush(Guid ConversationId, long MessageId);

internal sealed record MessageNotificationPush(Guid ConversationId, long MessageId, Guid AuthorId);

/// <summary>Pushed to the reader's own user group only when a read marker moved forward.</summary>
internal sealed record ReadMarkerMovedPush(Guid ConversationId, long LastReadMessageId);

internal sealed record ConversationChangedPush(Guid ConversationId);
