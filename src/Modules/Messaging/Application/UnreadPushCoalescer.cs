using ChatServer.Shared.Primitives;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>A room conversation whose batch window has passed: tell its members the unread count changed.</summary>
internal readonly record struct DueRoomUnread(ConversationId Conversation, RoomId Room);

/// <summary>
/// Coalesces "a room message was posted" into one marker per conversation per window (ADR-0032). The first message of an idle
/// conversation opens its window; every message inside it folds into the same marker; <see cref="TakeDue"/> hands the marker
/// out once the window has passed and forgets it, so sustained sending costs one push per member per window. Holds ids only and
/// decides nothing about access: who is told is read live, at flush time (INV-52, INV-68). In memory, because a lost marker is
/// repaired by the 30 s unread refresh (ADR-0018) and the server is a single instance (ADR-0004).
/// </summary>
internal sealed class UnreadPushCoalescer(TimeProvider clock, TimeSpan window)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ConversationId, (RoomId Room, DateTimeOffset DueAt)> _pending = [];

    public void Mark(ConversationId conversation, RoomId room)
    {
        lock (_gate)
        {
            _pending.TryAdd(conversation, (room, clock.GetUtcNow() + window));
        }
    }

    public IReadOnlyList<DueRoomUnread> TakeDue()
    {
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return [];
            }

            var now = clock.GetUtcNow();
            var due = _pending.Where(kv => kv.Value.DueAt <= now).Select(kv => new DueRoomUnread(kv.Key, kv.Value.Room)).ToList();
            foreach (var item in due)
            {
                _pending.Remove(item.Conversation);
            }

            return due;
        }
    }
}
