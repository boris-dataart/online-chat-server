using ChatServer.Modules.Rooms.Domain;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Spec §2.3.5: after a user-to-user ban, a pending room invitation between the pair would still put one
/// in front of the other, so it is withdrawn. Applied once per event through the inbox (INV-97).
/// ADR-0040: the withdrawal is bounded by the ban's version (<see cref="IIntegrationEvent.OccurredAt"/>) in one statement
/// in Rooms' own transaction, so a late delivery can only remove invitations that were pending when the ban was made
/// and never one created after the ban was lifted. See <see cref="BanInvitationCutoff"/>.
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

        // Frozen = a ban in either direction. The instant is read first, so whatever the answer, nothing newer is deleted.
        var checkedAt = clock.GetUtcNow();
        var banStands = await directChats.GetStateAsync(integrationEvent.BannedBy, integrationEvent.BannedUser, cancellationToken)
            == DirectChatState.Frozen;

        if (BanInvitationCutoff.Of(integrationEvent.OccurredAt, checkedAt, banStands) is { } cutoff)
        {
            var a = integrationEvent.BannedBy.Value;
            var b = integrationEvent.BannedUser.Value;
            await db.Invitations
                .Where(i => ((i.InviterId == a && i.InviteeId == b) || (i.InviterId == b && i.InviteeId == a)) && i.CreatedAt <= cutoff)
                .ExecuteDeleteAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }
}
