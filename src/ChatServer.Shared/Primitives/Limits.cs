namespace ChatServer.Shared.Primitives;

/// <summary>
/// Hard limits from docs/spec.md, mirrored in docs/invariants.md.
/// Configuration may lower these but never raise them past the spec.
/// </summary>
public static class Limits
{
    /// <summary>INV-10: message text ≤ 3 KB, measured as UTF-8 bytes (spec §2.5.2).</summary>
    public const int MaxMessageTextBytes = 3 * 1024;

    /// <summary>INV-11: images ≤ 3 MB (spec §3.4).</summary>
    public const long MaxImageBytes = 3L * 1024 * 1024;

    /// <summary>INV-12: files ≤ 20 MB (spec §3.4).</summary>
    public const long MaxFileBytes = 20L * 1024 * 1024;

    /// <summary>Request-body ceiling of the upload endpoint: largest attachment plus multipart/comment overhead.</summary>
    public const long MaxUploadRequestBytes = MaxFileBytes + (1L * 1024 * 1024);

    /// <summary>
    /// Request-body ceiling of every other endpoint. The largest JSON body is a presence snapshot of 1,000 ids (about 40 KB);
    /// anything bigger is refused with 413 before it is buffered, so an anonymous caller cannot make the server parse 21 MB.
    /// </summary>
    public const long MaxJsonRequestBytes = 64 * 1024;

    /// <summary>INV-02: a single room holds at most 1,000 participants (spec §3.1).</summary>
    public const int MaxRoomParticipants = 1000;

    /// <summary>INV-01: designed concurrency target (spec §1, §3.1).</summary>
    public const int TargetConcurrentUsers = 300;

    /// <summary>INV-31: AFK only after all tabs idle for MORE than one minute (spec §2.2.2).</summary>
    public static readonly TimeSpan AfkThreshold = TimeSpan.FromMinutes(1);

    /// <summary>INV-04: presence changes must reach observers within 2 s (spec §3.2).</summary>
    public static readonly TimeSpan PresencePropagationBudget = TimeSpan.FromSeconds(2);

    /// <summary>INV-03: messages must reach recipients within 3 s (spec §3.2).</summary>
    public static readonly TimeSpan MessageDeliveryBudget = TimeSpan.FromSeconds(3);

    public const int MinUsernameLength = 3;
    public const int MaxUsernameLength = 32;
    public const int MaxEmailLength = 320;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
    public const int MaxRoomNameLength = 64;
    public const int MaxRoomDescriptionLength = 1024;
    public const int MaxFileNameLength = 255;
    public const int MaxAttachmentCommentLength = 1024;
    public const int MaxFriendRequestTextLength = 500;

    /// <summary>Attachments carried by a single message.</summary>
    public const int MaxAttachmentsPerMessage = 10;

    /// <summary>Keyset history page size (INV-05).</summary>
    public const int DefaultHistoryPageSize = 50;
    public const int MaxHistoryPageSize = 100;

    /// <summary>Unread counts stop here per conversation (ADR-0029 §4).</summary>
    public const int MaxUnreadCount = 100;
}
