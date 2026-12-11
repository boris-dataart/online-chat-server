using ChatServer.Modules.Rooms.Domain;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>Pushed to the users a room change concerns: "re-read your rooms / this room". It carries no state (ADR-0022).</summary>
internal sealed record RoomChangedPush(Guid RoomId);

/// <summary>
/// Tells the users a committed room change concerns, so another tab or a removed member does not wait for the 30 s
/// refetch (ADR-0022, INV-68). Pushes are ephemeral and best effort: they run after the commit on their own bounded
/// token (never the request's, which a client disconnect cancels), and a lost push is repaired by the refetch
/// (ADR-0017). The payload is only the room id, so a push never carries anything a reader could not fetch.
/// </summary>
internal sealed partial class RoomPushes(RoomsDbContext db, IRealtimeNotifier notifier, ILogger<RoomPushes> logger)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    /// <summary>Membership, role or ban changed: the affected users, and (unless the room is gone) the owner and admins whose member list changed.</summary>
    public Task AccessChangedAsync(Guid roomId, IEnumerable<Guid> affected, bool includeAdmins = true)
        => SendAsync("RoomAccessChanged", roomId, affected, includeAdmins);

    /// <summary>An invitation was created, withdrawn, declined or used: the invitee, and the owner and admins who see the pending list.</summary>
    public Task InvitationsChangedAsync(Guid roomId, IEnumerable<Guid> affected, bool includeAdmins = true)
        => SendAsync("InvitationsChanged", roomId, affected, includeAdmins);

    private async Task SendAsync(string eventName, Guid roomId, IEnumerable<Guid> affected, bool includeAdmins)
    {
        using var postCommit = new CancellationTokenSource(Budget);
        try
        {
            var targets = affected.ToHashSet();
            if (includeAdmins)
            {
                targets.UnionWith(await db.Members.AsNoTracking()
                    .Where(m => m.RoomId == roomId && (m.Role == RoomRole.Owner || m.Role == RoomRole.Admin))
                    .Select(m => m.UserId)
                    .ToListAsync(postCommit.Token));
            }

            if (targets.Count > 0)
            {
                await notifier.ToUsersAsync([.. targets.Select(id => new UserId(id))], eventName, new RoomChangedPush(roomId), postCommit.Token);
            }
        }
#pragma warning disable CA1031 // The change is committed; a failed or slow push is repaired by the next refetch.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPushFailed(logger, ex, eventName, roomId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not push {EventName} for room {RoomId} after the change was committed")]
    private static partial void LogPushFailed(ILogger logger, Exception ex, string eventName, Guid roomId);
}
