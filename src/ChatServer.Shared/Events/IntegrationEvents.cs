using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Events;

/// <summary>Marker for facts one module publishes and others react to (ADR-0006).</summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAt { get; }
}

/// <summary>
/// An event that must not be lost (ADR-0015). It is written to the publisher's outbox in the same transaction as the
/// change and delivered at least once; consumers must be idempotent. Publish it with <c>ModuleOutbox&lt;TContext&gt;</c>.
/// </summary>
public interface IDurableIntegrationEvent : IIntegrationEvent;

/// <summary>
/// An event about live, in-memory state (presence, open connections, a message push) that is meaningless after a restart.
/// It is dispatched in-process and is not replayed (ADR-0015). Publish it with <see cref="IIntegrationEventPublisher"/>.
/// </summary>
public interface IEphemeralIntegrationEvent : IIntegrationEvent;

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
public sealed record UserDeleted(UserId UserId) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>
/// Identity: a password reset was requested for a registered email (INV-99). Identity's own handler mails the link.
/// It is written to the outbox in the transaction that issues the token, so the mail survives a crash or a mail-server outage.
/// <paramref name="Token"/> is the one-time secret: it is usable for at most an hour and once, so a row older than that holds nothing live.
/// </summary>
public sealed record PasswordResetRequested(UserId UserId, string Email, string Username, string Token) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>Rooms: room deleted (INV-70). Messaging deletes the room conversation and its messages.</summary>
public sealed record RoomDeleted(RoomId RoomId) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>Messaging: conversation and its messages deleted. Attachments purges rows, then files (INV-54).</summary>
public sealed record ConversationDeleted(ConversationId ConversationId) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>
/// Rooms: a member left, was removed (= banned, INV-65) or the room was deleted. Hub drops the group subscription.
/// <paramref name="MembershipVersion"/> is the <c>JoinedAt</c> of the membership that ended, the version of this fact (ADR-0040):
/// a membership that starts later has a later version, so a late delivery can tell "the member is back" from "still gone".
/// Null in a row written before ADR-0040: the handler then applies the change as it always did.
/// </summary>
public sealed record RoomMemberRemoved(RoomId RoomId, UserId UserId, UserId? RemovedBy, bool Banned, DateTimeOffset? MembershipVersion = null)
    : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>
/// Social: user-to-user ban (INV-41). The DM freeze is a live check in <c>IDirectChatPolicy</c>;
/// Messaging handles this only to tell both participants the conversation changed.
/// Its version is <see cref="IIntegrationEvent.OccurredAt"/>, stamped inside the ban's transaction (ADR-0040): Rooms withdraws only
/// the invitations created at or before it.
/// </summary>
public sealed record UserBanned(UserId BannedBy, UserId BannedUser) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>Social: friendship ended by removal or ban.</summary>
public sealed record FriendshipEnded(UserId A, UserId B) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>
/// Messaging: a message was committed together with the claim token of the drafts it carries (INV-83, ADR-0024).
/// Attachments binds <paramref name="AttachmentIds"/> to it, but only those still held by <paramref name="ClaimToken"/>.
/// Written to the outbox in the message's transaction, so a crash after the commit cannot lose the binding.
/// </summary>
public sealed record MessageAttachmentsClaimed(
    ConversationId ConversationId,
    MessageId MessageId,
    UserId AuthorId,
    Guid ClaimToken,
    IReadOnlyList<AttachmentId> AttachmentIds) : IntegrationEvent, IDurableIntegrationEvent;

/// <summary>Messaging: a message was hard-deleted (spec §2.5.5). Its attachments stay stored (spec §2.4.8, ADR-0029 §4). No consumer yet.</summary>
public sealed record MessageDeleted(ConversationId ConversationId, MessageId MessageId, UserId DeletedBy) : IntegrationEvent, IEphemeralIntegrationEvent;

/// <summary>Presence: a user's aggregated status changed (INV-04).</summary>
public sealed record PresenceChanged(UserId UserId, PresenceStatus Status) : IntegrationEvent, IEphemeralIntegrationEvent;
