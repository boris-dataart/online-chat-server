using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// INV-25: when an account is deleted, rooms it owned are deleted (members, bans and invitations cascade) and
/// <see cref="RoomDeleted"/> starts the message and file purge (INV-70). The user's membership in every other
/// room, their invitations and their bans are removed. A second run finds nothing to do (ADR-0006). Because the
/// rows are deleted before events go out, <see cref="RoomDeleted"/> is published first and every publish is attempted.
/// </summary>
internal sealed class UserDeletedHandler(RoomsDbContext db, IIntegrationEventPublisher events)
    : IIntegrationEventHandler<UserDeleted>
{
    public async Task HandleAsync(UserDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var user = integrationEvent.UserId;

        // One transaction: a failure part-way must roll everything back, otherwise a retry would find the owned
        // rooms already gone and never publish RoomDeleted, stranding their messages and files (INV-70).
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        var ownedRoomIds = await db.Rooms.Where(r => r.OwnerId == user.Value).Select(r => r.Id).ToListAsync(cancellationToken);
        var ownedRoomMembers = ownedRoomIds.Count == 0
            ? []
            : await db.Members.Where(m => ownedRoomIds.Contains(m.RoomId))
                .Select(m => new { m.RoomId, m.UserId })
                .ToListAsync(cancellationToken);

        var otherRoomIds = await db.Members
            .Where(m => m.UserId == user.Value && !ownedRoomIds.Contains(m.RoomId))
            .Select(m => m.RoomId)
            .ToListAsync(cancellationToken);

        // Database first, notifications after the changes are committed.
        await db.Rooms.Where(r => ownedRoomIds.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
        await db.Members.Where(m => m.UserId == user.Value).ExecuteDeleteAsync(cancellationToken);
        await db.Invitations.Where(i => i.InviteeId == user.Value || i.InviterId == user.Value).ExecuteDeleteAsync(cancellationToken);
        await db.Bans.Where(b => b.UserId == user.Value).ExecuteDeleteAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        // RoomDeleted goes first: it starts the message and file purge (INV-70, INV-54), so a failing
        // notification later in this method can never strand an owned room's content. A failure in one
        // publish does not stop the others; all failures are rethrown together at the end.
        List<Exception>? failures = null;
        async Task PublishAsync<TEvent>(TEvent e)
            where TEvent : IIntegrationEvent
        {
            try
            {
                await events.PublishAsync(e, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                (failures ??= []).Add(ex);
            }
        }

        foreach (var roomId in ownedRoomIds)
        {
            await PublishAsync(new RoomDeleted(new RoomId(roomId)));
        }

        foreach (var member in ownedRoomMembers.Where(m => m.UserId != user.Value))
        {
            await PublishAsync(new RoomMemberRemoved(new RoomId(member.RoomId), new UserId(member.UserId), RemovedBy: null, Banned: false));
        }

        foreach (var roomId in otherRoomIds)
        {
            await PublishAsync(new RoomMemberRemoved(new RoomId(roomId), user, RemovedBy: null, Banned: false));
        }

        if (failures is not null)
        {
            throw new AggregateException("One or more notifications failed while handling UserDeleted for Rooms.", failures);
        }
    }
}
