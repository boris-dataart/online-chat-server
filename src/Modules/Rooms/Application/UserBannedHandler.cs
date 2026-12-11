using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Spec §2.3.5: after a user-to-user ban, a pending room invitation between the pair would still put one
/// in front of the other, so it is withdrawn. Applied once per event through the inbox (INV-97) and only while the ban still stands.
/// </summary>
internal sealed class UserBannedHandler(RoomsDbContext db, IDirectChatPolicy directChats, TimeProvider clock) : IIntegrationEventHandler<UserBanned>
{
    public async Task HandleAsync(UserBanned integrationEvent, CancellationToken cancellationToken)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.TryBeginAsync(integrationEvent.EventId, typeof(UserBannedHandler).FullName!, clock, cancellationToken))
        {
            return;
        }

        // ADR-0015: delivery order is not guaranteed. A late retry must not delete an invitation made after an unban,
        // so act only while the ban still stands (Frozen = a ban in either direction).
        if (await directChats.GetStateAsync(integrationEvent.BannedBy, integrationEvent.BannedUser, cancellationToken)
            == DirectChatState.Frozen)
        {
            var a = integrationEvent.BannedBy.Value;
            var b = integrationEvent.BannedUser.Value;
            await db.Invitations
                .Where(i => (i.InviterId == a && i.InviteeId == b) || (i.InviterId == b && i.InviteeId == a))
                .ExecuteDeleteAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }
}
