namespace ChatServer.Modules.Attachments.Domain;

internal enum AttachmentKind
{
    /// <summary>Rendered inline; ≤ 3 MB (INV-11).</summary>
    Image = 1,
    /// <summary>Any file type; ≤ 20 MB (INV-12).</summary>
    File = 2,
}

/// <summary>
/// Attachment metadata. The bytes live on local disk under an opaque <see cref="StorageKey"/>;
/// the user's original file name is preserved here only (INV-50) and never used as a path.
/// The row outlives the uploader's access to the conversation (INV-53) and is removed only when
/// the conversation is deleted.
/// </summary>
internal sealed class Attachment
{
    public required Guid Id { get; init; }

    /// <summary>No FK: conversations live in the messaging schema (ADR-0001).</summary>
    public required Guid ConversationId { get; init; }

    /// <summary>Set once the message carrying this attachment is posted.</summary>
    public long? MessageId { get; set; }

    public required Guid UploaderId { get; init; }

    public required string OriginalFileName { get; init; }

    public required string ContentType { get; init; }

    public required long SizeBytes { get; init; }

    public required AttachmentKind Kind { get; init; }

    public required string StorageKey { get; init; }

    public string? Comment { get; set; }

    /// <summary>
    /// The send that holds this draft while its message is being committed (ADR-0024). Cleared when the message is bound or
    /// the send gives up. A claim past <see cref="ClaimExpiresAt"/> no longer protects the draft. Always null once
    /// <see cref="MessageId"/> is set. The draft sweep skips claimed rows until the claim ran out before its cutoff (ADR-0031, <see cref="DraftRetention"/>).
    /// </summary>
    public Guid? ClaimToken { get; set; }

    public DateTimeOffset? ClaimExpiresAt { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>How long a send may hold a draft before its message commits. The commit takes milliseconds; the rest is margin for a slow database.</summary>
internal static class AttachmentClaim
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
}
