using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;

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

    public Guid? OtherParticipant(Guid userId)
        => userId == DirectUserLowId ? DirectUserHighId : userId == DirectUserHighId ? DirectUserLowId : null;

    public static Result<Conversation> CreateDirect(Guid a, Guid b, DateTimeOffset now)
    {
        if (a == b)
        {
            return Result.Fail<Conversation>(new ValidationError("direct_with_self", "You cannot message yourself."));
        }

        var (low, high) = Canonical(a, b);
        return Result.Ok(new Conversation
        {
            Id = Guid.CreateVersion7(),
            Kind = ConversationKind.Direct,
            DirectUserLowId = low,
            DirectUserHighId = high,
            CreatedAt = now,
        });
    }

    public static Conversation CreateForRoom(Guid roomId, DateTimeOffset now)
        => new() { Id = Guid.CreateVersion7(), Kind = ConversationKind.Room, RoomId = roomId, CreatedAt = now };

    /// <summary>INV-43: the pair is stored once, ordered, matching <c>direct_user_low_id &lt; direct_user_high_id</c>.</summary>
    public static (Guid Low, Guid High) Canonical(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
}
