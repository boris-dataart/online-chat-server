using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Events;

/// <summary>Marker for facts one module publishes and others react to (ADR-0006).</summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAt { get; }
}

public abstract record IntegrationEvent : IIntegrationEvent
{
    public Guid EventId { get; init; } = Guid.CreateVersion7();

    /// <summary>
    /// Stamped by the publisher from the injected <see cref="TimeProvider"/> when left at its default,
    /// so tests control it (CLAUDE.md conventions).
    /// </summary>
    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>Identity: account removed (INV-25). Rooms deletes owned rooms and memberships; Social drops relations.</summary>
public sealed record UserDeleted(UserId UserId) : IntegrationEvent;

/// <summary>Rooms: room deleted (INV-70). Messaging deletes the room conversation and its messages.</summary>
public sealed record RoomDeleted(RoomId RoomId) : IntegrationEvent;

/// <summary>Messaging: conversation and its messages deleted. Attachments purges rows, then files (INV-54).</summary>
public sealed record ConversationDeleted(ConversationId ConversationId) : IntegrationEvent;

/// <summary>Rooms: a member left, was removed (= banned, INV-65) or the room was deleted. Hub drops the group subscription.</summary>
public sealed record RoomMemberRemoved(RoomId RoomId, UserId UserId, UserId? RemovedBy, bool Banned) : IntegrationEvent;

/// <summary>
/// Social: user-to-user ban (INV-41). The DM freeze is a live check in <c>IDirectChatPolicy</c>;
/// Messaging handles this only to tell both participants the conversation changed.
/// </summary>
public sealed record UserBanned(UserId BannedBy, UserId BannedUser) : IntegrationEvent;

/// <summary>Social: friendship ended by removal or ban.</summary>
public sealed record FriendshipEnded(UserId A, UserId B) : IntegrationEvent;

/// <summary>
/// Messaging: a message was persisted (INV-83). Attachments binds <paramref name="AttachmentIds"/> to it.
/// Handlers must be idempotent (ADR-0006).
/// </summary>
public sealed record MessagePosted(
    ConversationId ConversationId,
    MessageId MessageId,
    UserId AuthorId,
    IReadOnlyList<AttachmentId> AttachmentIds) : IntegrationEvent;

/// <summary>Messaging: a message was hard-deleted (spec §2.5.5). Its attachments stay stored (spec §2.4.8, §8.4). No consumer yet.</summary>
public sealed record MessageDeleted(ConversationId ConversationId, MessageId MessageId, UserId DeletedBy) : IntegrationEvent;

/// <summary>Presence: a user's aggregated status changed (INV-04).</summary>
public sealed record PresenceChanged(UserId UserId, PresenceStatus Status) : IntegrationEvent;
