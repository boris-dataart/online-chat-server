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

/// <summary>
/// Implemented by Attachments. The lookups and the claim step Messaging needs to attach files to messages (ADR-0013, ADR-0024).
/// <see cref="ClaimAsync"/> and <see cref="ReleaseAsync"/> are synchronous writes by design: the claim must be atomic and finished before the message commits.
/// </summary>
public interface IAttachmentCatalog
{
    /// <summary>
    /// Claims, for one send, the drafts with these ids that were uploaded by <paramref name="uploaderId"/> to this conversation, are not
    /// bound to a message and are not held by a live claim of another send, and returns the ones now held. Ids that do not qualify
    /// are simply absent (the caller compares counts). One atomic step, so two sends can never both claim a draft. The claim
    /// expires, so a send that dies before its message commits leaves a draft that becomes usable again; claiming again with the
    /// same <paramref name="claimToken"/> is idempotent (ADR-0024).
    /// </summary>
    Task<IReadOnlyList<AttachmentInfo>> ClaimAsync(
        ConversationId conversationId,
        UserId uploaderId,
        IReadOnlyCollection<AttachmentId> ids,
        Guid claimToken,
        CancellationToken cancellationToken);

    /// <summary>
    /// Drops the claim a send took, for a send that is known not to have committed its message. Drafts already bound
    /// are left alone. Idempotent; the claim would expire anyway, this only makes the drafts usable at once.
    /// </summary>
    Task ReleaseAsync(Guid claimToken, CancellationToken cancellationToken);

    /// <summary>Attachments bound to the given messages of one conversation (one batch per history page).</summary>
    Task<IReadOnlyList<AttachmentInfo>> GetForMessagesAsync(
        ConversationId conversationId,
        IReadOnlyCollection<MessageId> messageIds,
        CancellationToken cancellationToken);
}
