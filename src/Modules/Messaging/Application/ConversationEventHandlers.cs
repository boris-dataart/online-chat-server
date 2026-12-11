using ChatServer.Modules.Messaging.Domain;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// INV-68: a user who left or was removed (= banned) stops receiving the room's live feed at once.
/// ADR-0040: the event carries the version of the membership that ended. A later membership makes the event stale; a stale
/// event does nothing. What is left is fenced by the same version in <see cref="IRealtimeNotifier"/>, which drops only
/// subscriptions granted under that membership or an older one, in one step with its own check.
/// </summary>
internal sealed class RoomMemberRemovedHandler(MessagingDbContext db, IRealtimeNotifier notifier, IRoomAccessQuery rooms)
    : IIntegrationEventHandler<RoomMemberRemoved>
{
    public async Task HandleAsync(RoomMemberRemoved integrationEvent, CancellationToken cancellationToken)
    {
        // ADR-0015: delivery order is not guaranteed. A late retry must not cut off a member who rejoined.
        // Fail closed: only an affirmative later membership (or, for a row from before ADR-0040, any current role) skips.
        if (await IsStaleAsync(integrationEvent, cancellationToken))
        {
            return;
        }

        var conversationIds = await db.Conversations.AsNoTracking()
            .Where(c => c.RoomId == integrationEvent.RoomId.Value)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        foreach (var id in conversationIds)
        {
            await notifier.RemoveUserFromConversationAsync(new ConversationId(id), integrationEvent.UserId, integrationEvent.MembershipVersion, cancellationToken);
        }
    }

    private async Task<bool> IsStaleAsync(RoomMemberRemoved e, CancellationToken ct)
    {
        if (e.MembershipVersion is not { } ended)
        {
            return await rooms.GetRoleAsync(e.RoomId, e.UserId, ct) != RoomRole.None;
        }

        return await rooms.GetMembershipVersionAsync(e.RoomId, e.UserId, ct) is { } current && current > ended;
    }
}

/// <summary>INV-41: tells both participants their DM changed state (frozen or no longer friends).</summary>
internal sealed class DirectConversationStateNotifier(MessagingDbContext db, IRealtimeNotifier notifier)
    : IIntegrationEventHandler<UserBanned>, IIntegrationEventHandler<FriendshipEnded>
{
    public Task HandleAsync(UserBanned integrationEvent, CancellationToken cancellationToken)
        => NotifyAsync(integrationEvent.BannedBy, integrationEvent.BannedUser, cancellationToken);

    public Task HandleAsync(FriendshipEnded integrationEvent, CancellationToken cancellationToken)
        => NotifyAsync(integrationEvent.A, integrationEvent.B, cancellationToken);

    private async Task NotifyAsync(UserId a, UserId b, CancellationToken cancellationToken)
    {
        var (low, high) = Conversation.Canonical(a.Value, b.Value);
        var conversationId = await db.Conversations.AsNoTracking()
            .Where(c => c.Kind == ConversationKind.Direct && c.DirectUserLowId == low && c.DirectUserHighId == high)
            .Select(c => (Guid?)c.Id)
            .SingleOrDefaultAsync(cancellationToken);

        if (conversationId is { } id)
        {
            await notifier.ToUsersAsync([a, b], "ConversationStateChanged", new ConversationChangedPush(id), cancellationToken);
        }
    }
}
