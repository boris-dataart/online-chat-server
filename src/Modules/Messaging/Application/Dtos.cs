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

internal sealed record UnreadItemDto(Guid ConversationId, int Count);

internal sealed record UnreadDto(IReadOnlyList<UnreadItemDto> Conversations);

internal sealed record MessageDeletedPush(Guid ConversationId, long MessageId);

internal sealed record MessageNotificationPush(Guid ConversationId, long MessageId, Guid AuthorId);

internal sealed record ConversationChangedPush(Guid ConversationId);
