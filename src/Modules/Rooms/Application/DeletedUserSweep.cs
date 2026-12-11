using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Sweeps;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Reconciliation for Rooms (ADR-0030, INV-25). The <c>UserDeleted</c> handler takes no room lock, so a join, invite or ban that was
/// already past authentication can commit a row for the deleted user after the handler ran, and a room created at that moment can
/// have an owner that is already gone. The pass:
/// <list type="number">
///   <item>deletes every room whose owner no longer exists through <see cref="RoomsService.DeleteOwnerlessAsync"/>, the delete
///   path that enqueues <see cref="RoomDeleted"/> in the same transaction (INV-70, INV-95);</item>
///   <item>removes memberships, invitations (as invitee or inviter) and bans of deleted users, one room at a time under the room
///   lock, so the 1,000-participant count (INV-02) is right again and a concurrent join or ban sees either all or none of it.</item>
/// </list>
/// Presence observers are derived from these rows (<see cref="CoMemberPresenceObserverSource"/>), so no separate observer rows exist.
/// A directory read that fails throws before anything is removed (fail closed); a failure while changing one room is logged and the
/// other rooms still go, the next pass retries it. Each step is idempotent.
/// </summary>
internal sealed partial class RoomsDeletedUserSweep(
    RoomsDbContext db,
    IUserDirectory users,
    RoomsService rooms,
    RoomPushes pushes,
    ModuleOutbox<RoomsDbContext> outbox,
    IOptions<DeletedUserSweepOptions> options,
    ILogger<RoomsDeletedUserSweep> logger) : IDeletedUserSweep
{
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var batch = options.Value.BatchSize;
        var removed = 0;

        await foreach (var ghosts in DeletedUserScan.GhostBatchesAsync(db.Rooms.AsNoTracking().Select(r => r.OwnerId), users, batch, cancellationToken))
        {
            var roomIds = await db.Rooms.AsNoTracking().Where(r => ghosts.Contains(r.OwnerId)).Select(r => r.Id).ToListAsync(cancellationToken);
            foreach (var roomId in roomIds)
            {
                removed += await GuardedAsync(roomId, async () => await rooms.DeleteOwnerlessAsync(roomId, cancellationToken) ? 1 : 0, cancellationToken);
            }
        }

        var sources = new IQueryable<Guid>[]
        {
            db.Members.AsNoTracking().Select(m => m.UserId),
            db.Bans.AsNoTracking().Select(b => b.UserId),
            db.Invitations.AsNoTracking().Select(i => i.InviteeId),
            db.Invitations.AsNoTracking().Select(i => i.InviterId),
        };
        foreach (var source in sources)
        {
            await foreach (var ghosts in DeletedUserScan.GhostBatchesAsync(source, users, batch, cancellationToken))
            {
                var roomIds = await db.Members.AsNoTracking().Where(m => ghosts.Contains(m.UserId)).Select(m => m.RoomId)
                    .Union(db.Bans.AsNoTracking().Where(b => ghosts.Contains(b.UserId)).Select(b => b.RoomId))
                    .Union(db.Invitations.AsNoTracking().Where(i => ghosts.Contains(i.InviteeId) || ghosts.Contains(i.InviterId)).Select(i => i.RoomId))
                    .ToListAsync(cancellationToken);
                foreach (var roomId in roomIds)
                {
                    removed += await GuardedAsync(roomId, () => RemoveGhostRowsAsync(roomId, ghosts, cancellationToken), cancellationToken);
                }
            }
        }

        return removed;
    }

    private async Task<int> RemoveGhostRowsAsync(Guid roomId, IReadOnlyList<Guid> ghosts, CancellationToken ct)
    {
        List<Guid> removedMembers;
        List<Guid> removedInvitees;
        int rows;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var room = await db.LockRoomAsync(roomId, ct);
            if (room is null || ghosts.Contains(room.OwnerId))
            {
                return 0; // gone already; an owner-less room is deleted whole, never stripped of its owner row
            }

            var memberships = await db.Members.Where(m => m.RoomId == roomId && ghosts.Contains(m.UserId)).Select(m => new { m.UserId, m.JoinedAt }).ToListAsync(ct);
            removedMembers = memberships.ConvertAll(m => m.UserId);
            removedInvitees = await db.Invitations
                .Where(i => i.RoomId == roomId && (ghosts.Contains(i.InviteeId) || ghosts.Contains(i.InviterId)))
                .Select(i => i.InviteeId).ToListAsync(ct);
            rows = await db.Members.Where(m => m.RoomId == roomId && ghosts.Contains(m.UserId)).ExecuteDeleteAsync(ct);
            rows += await db.Invitations.Where(i => i.RoomId == roomId && (ghosts.Contains(i.InviteeId) || ghosts.Contains(i.InviterId))).ExecuteDeleteAsync(ct);
            rows += await db.Bans.Where(b => b.RoomId == roomId && ghosts.Contains(b.UserId)).ExecuteDeleteAsync(ct);
            if (rows == 0)
            {
                return 0;
            }

            foreach (var membership in memberships)
            {
                await outbox.EnqueueAsync(
                    new RoomMemberRemoved(new RoomId(roomId), new UserId(membership.UserId), RemovedBy: null, Banned: false, membership.JoinedAt), ct);
            }

            await tx.CommitAsync(ct);
        }

        await outbox.DispatchAsync();

        // Admins see the member list change and invitees lose a pending invitation, as after any other membership change (ADR-0022).
        await pushes.AccessChangedAsync(roomId, removedMembers.Where(id => !ghosts.Contains(id)));
        await pushes.InvitationsChangedAsync(roomId, removedInvitees.Where(id => !ghosts.Contains(id)));
        return rows;
    }

    private async Task<int> GuardedAsync(Guid roomId, Func<Task<int>> change, CancellationToken ct)
    {
        try
        {
            return await change();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One failing room must not stop the pass; the next pass retries it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRoomFailed(logger, ex, roomId);
            return 0;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Deleted-user sweep could not reconcile room {RoomId}; it is retried on the next pass")]
    private static partial void LogRoomFailed(ILogger logger, Exception ex, Guid roomId);
}
