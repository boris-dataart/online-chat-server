using ChatServer.Shared.Contracts;

namespace ChatServer.Modules.Messaging.Application;

internal sealed record ConversationDto(Guid Id, string Kind, Guid? RoomId, Guid? OtherUserId, string Access);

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
