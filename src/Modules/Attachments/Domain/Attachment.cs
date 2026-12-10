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

    public required DateTimeOffset CreatedAt { get; init; }
}
