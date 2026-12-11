using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>Public projection of an uploaded attachment. Never carries the storage key (INV-50).</summary>
public sealed record AttachmentInfo(
    AttachmentId Id,
    ConversationId ConversationId,
    MessageId? MessageId,
    UserId UploaderId,
    string FileName,
    string ContentType,
    long SizeBytes,
    bool IsImage,
    string? Comment);

/// <summary>Implemented by Attachments. Read-only lookups Messaging needs to attach files to messages (ADR-0013).</summary>
public interface IAttachmentCatalog
{
    /// <summary>
    /// Attachments with these ids that were uploaded by <paramref name="uploaderId"/> to this conversation
    /// and are not yet bound to a message. Ids that do not qualify are simply absent.
    /// </summary>
    Task<IReadOnlyList<AttachmentInfo>> GetUnboundAsync(
        ConversationId conversationId,
        UserId uploaderId,
        IReadOnlyCollection<AttachmentId> ids,
        CancellationToken cancellationToken);

    /// <summary>Attachments bound to the given messages of one conversation (one batch per history page).</summary>
    Task<IReadOnlyList<AttachmentInfo>> GetForMessagesAsync(
        ConversationId conversationId,
        IReadOnlyCollection<MessageId> messageIds,
        CancellationToken cancellationToken);
}
