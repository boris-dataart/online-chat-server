using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Spec §2.3.5: after a user-to-user ban, a pending room invitation between the pair would still put one
/// in front of the other, so it is withdrawn. Idempotent (ADR-0006).
/// </summary>
internal sealed class UserBannedHandler(RoomsDbContext db) : IIntegrationEventHandler<UserBanned>
{
    public Task HandleAsync(UserBanned integrationEvent, CancellationToken cancellationToken)
    {
        var a = integrationEvent.BannedBy.Value;
        var b = integrationEvent.BannedUser.Value;
        return db.Invitations
            .Where(i => (i.InviterId == a && i.InviteeId == b) || (i.InviterId == b && i.InviteeId == a))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
