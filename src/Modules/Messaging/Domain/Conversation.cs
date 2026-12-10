namespace ChatServer.Modules.Messaging.Domain;

internal enum ConversationKind
{
    Room = 1,
    Direct = 2,
}

/// <summary>
/// A room chat or a personal dialog: personal dialogs are chats with exactly two fixed participants
/// (spec §2.5.1). Direct pairs are stored in canonical order. Whether a DM is writable is decided live
/// by <c>IDirectChatPolicy</c> rather than stored here, so there is one source of truth for bans (INV-41).
/// </summary>
internal sealed class Conversation
{
    public required Guid Id { get; init; }

    public required ConversationKind Kind { get; init; }

    public Guid? RoomId { get; init; }

    public Guid? DirectUserLowId { get; init; }

    public Guid? DirectUserHighId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public bool IsDirectParticipant(Guid userId) => userId == DirectUserLowId || userId == DirectUserHighId;
}
