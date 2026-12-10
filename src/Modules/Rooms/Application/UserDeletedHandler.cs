using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// INV-25: when an account is deleted, rooms it owned are deleted (members, bans and invitations cascade) and
/// <see cref="RoomDeleted"/> starts the message and file purge (INV-70). The user's membership in every other
/// room, their invitations and their bans are removed. Safe to run twice: a second run finds nothing (ADR-0006).
/// </summary>
internal sealed class UserDeletedHandler(RoomsDbContext db, IIntegrationEventPublisher events)
    : IIntegrationEventHandler<UserDeleted>
{
    public async Task HandleAsync(UserDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var user = integrationEvent.UserId;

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

        foreach (var member in ownedRoomMembers.Where(m => m.UserId != user.Value))
        {
            await events.PublishAsync(
                new RoomMemberRemoved(new RoomId(member.RoomId), new UserId(member.UserId), RemovedBy: null, Banned: false),
                cancellationToken);
        }

        foreach (var roomId in ownedRoomIds)
        {
            await events.PublishAsync(new RoomDeleted(new RoomId(roomId)), cancellationToken);
        }

        foreach (var roomId in otherRoomIds)
        {
            await events.PublishAsync(new RoomMemberRemoved(new RoomId(roomId), user, RemovedBy: null, Banned: false), cancellationToken);
        }
    }
}
