using System.Linq.Expressions;
using ChatServer.Modules.Identity.Domain;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Identity.Application;

/// <summary>
/// The one place sessions are revoked in bulk. It returns the ids it revoked so callers can announce them with
/// <see cref="SessionRevoked"/> after their transaction commits; Host then closes those sessions' open realtime
/// connections (INV-24, INV-25).
/// </summary>
internal sealed class SessionRevocations(
    IdentityDbContext db,
    IIntegrationEventPublisher events,
    TimeProvider clock,
    ILogger<SessionRevocations> logger)
{
    /// <summary>Revokes the matching sessions that are still active and returns their ids.</summary>
    public async Task<IReadOnlyList<Guid>> RevokeAsync(Expression<Func<Session, bool>> filter, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = await ActiveIdsAsync(filter, ct);
        if (ids.Count > 0)
        {
            await db.Sessions
                .Where(s => ids.Contains(s.Id) && s.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        }

        return ids;
    }

    /// <summary>
    /// Ids of matching sessions that are not revoked, without changing them. Expired ones are included: a connection
    /// opened before the session expired may still be open.
    /// </summary>
    public async Task<List<Guid>> ActiveIdsAsync(Expression<Func<Session, bool>> filter, CancellationToken ct)
    {
        return await db.Sessions.AsNoTracking()
            .Where(filter)
            .Where(s => s.RevokedAt == null)
            .Select(s => s.Id)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Announces revoked sessions. The database change is already committed, so a failing listener is logged and
    /// never turns the caller's successful request into an error. It deliberately takes no cancellation token: a
    /// client that disconnects after the commit must not leave the session's open connections running.
    /// </summary>
    public async Task AnnounceAsync(UserId userId, IEnumerable<Guid> sessionIds)
    {
        foreach (var id in sessionIds)
        {
            try
            {
                await events.PublishAsync(new SessionRevoked(userId, new SessionId(id)), CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not announce revoked session {SessionId}; its open connections may stay open.", id);
            }
        }
    }
}
