using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// INV-25: when an account is deleted, rooms it owned are deleted (members, bans and invitations cascade) and
/// <see cref="RoomDeleted"/> starts the message and file purge (INV-70). The user's membership in every other
/// room, their invitations and their bans are removed.
/// One transaction does the deletes, the inbox marker and the outbox rows (INV-95, INV-97): a failure part-way rolls
/// everything back, so a retry still sees the owned rooms; a replay after the commit finds the marker and does nothing.
/// <see cref="RoomDeleted"/> is enqueued first, so it is delivered first.
/// </summary>
internal sealed class UserDeletedHandler(RoomsDbContext db, ModuleOutbox<RoomsDbContext> outbox, TimeProvider clock)
    : IIntegrationEventHandler<UserDeleted>
{
    public async Task HandleAsync(UserDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var user = integrationEvent.UserId;

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (!await db.TryBeginAsync(integrationEvent.EventId, typeof(UserDeletedHandler).FullName!, clock, cancellationToken))
            {
                return;
            }

            var ownedRoomIds = await db.Rooms.Where(r => r.OwnerId == user.Value).Select(r => r.Id).ToListAsync(cancellationToken);
            var ownedRoomMembers = ownedRoomIds.Count == 0
                ? []
                : await db.Members.Where(m => ownedRoomIds.Contains(m.RoomId))
                    .Select(m => new { m.RoomId, m.UserId, m.JoinedAt })
                    .ToListAsync(cancellationToken);

            var otherMemberships = await db.Members
                .Where(m => m.UserId == user.Value && !ownedRoomIds.Contains(m.RoomId))
                .Select(m => new { m.RoomId, m.JoinedAt })
                .ToListAsync(cancellationToken);

            await db.Rooms.Where(r => ownedRoomIds.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
            await db.Members.Where(m => m.UserId == user.Value).ExecuteDeleteAsync(cancellationToken);
            await db.Invitations.Where(i => i.InviteeId == user.Value || i.InviterId == user.Value).ExecuteDeleteAsync(cancellationToken);
            await db.Bans.Where(b => b.UserId == user.Value).ExecuteDeleteAsync(cancellationToken);

            // One round trip per batch, not per row (ADR-0041): an owner of a few full rooms has thousands of members.
            await outbox.EnqueueManyAsync(ownedRoomIds.ConvertAll(roomId => new RoomDeleted(new RoomId(roomId))), cancellationToken);
            await outbox.EnqueueManyAsync(
                ownedRoomMembers.Where(m => m.UserId != user.Value)
                    .Select(m => new RoomMemberRemoved(new RoomId(m.RoomId), new UserId(m.UserId), RemovedBy: null, Banned: false, m.JoinedAt))
                    .Concat(otherMemberships.Select(m => new RoomMemberRemoved(new RoomId(m.RoomId), user, RemovedBy: null, Banned: false, m.JoinedAt)))
                    .ToList(),
                cancellationToken);

            await tx.CommitAsync(cancellationToken);
        }

        await outbox.DispatchWithinAsync(cancellationToken); // within the outer dispatch's budget (ADR-0041)
    }
}
