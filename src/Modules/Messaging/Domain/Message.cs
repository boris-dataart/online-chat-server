namespace ChatServer.Modules.Messaging.Domain;

/// <summary>
/// Persisted chat message. <see cref="Id"/> is a database identity and the ordering / keyset-paging key
/// (INV-80, ADR-0009). Text is limited to 3 KB of UTF-8 (INV-10), enforced in the app and by a CHECK.
/// </summary>
internal sealed class Message
{
    public long Id { get; init; }

    public required Guid ConversationId { get; init; }

    /// <summary>No FK: users live in another schema. A deleted author renders as a tombstone (INV-25).</summary>
    public required Guid AuthorId { get; init; }

    public string? Text { get; set; }

    public long? ReplyToId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Non-null drives the gray "edited" indicator (INV-81).</summary>
    public DateTimeOffset? EditedAt { get; set; }
}
