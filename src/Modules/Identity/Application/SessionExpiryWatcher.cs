using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity.Application;

/// <summary>What the expiry check needs to know about one session.</summary>
internal sealed record SessionExpiryRow(Guid SessionId, Guid UserId, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);

/// <summary>Reads the stored state of sessions by id. A seam so the watcher's logic is testable without a database.</summary>
internal interface ISessionExpirySource
{
    Task<IReadOnlyList<SessionExpiryRow>> LookupAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken ct);
}

internal sealed class SessionExpirySource(IdentityDbContext db) : ISessionExpirySource
{
    public async Task<IReadOnlyList<SessionExpiryRow>> LookupAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken ct)
        => await db.Sessions.AsNoTracking()
            .Where(s => sessionIds.Contains(s.Id))
            .Select(s => new SessionExpiryRow(s.Id, s.UserId, s.ExpiresAt, s.RevokedAt))
            .ToListAsync(ct);
}

/// <summary>
/// Authentication checks a session only when a connection is made, so a session that reaches its absolute expiry
/// would keep an already open hub connection alive (INV-24). Every <see cref="SessionExpiryOptions.ExpiryCheckIntervalMs"/>
/// this looks up the sessions of the open connections (one query for all of them, never a timer per session) and
/// announces <see cref="SessionRevoked"/> for the ones that are no longer valid. Host closes their connections through
/// the same path as a sign-out (ADR-0012, ADR-0027). It adds no inactivity timeout (INV-26).
/// </summary>
internal sealed partial class SessionExpiryWatcher(
    IOpenConnectionSessions openConnections,
    IServiceScopeFactory scopes,
    IOptions<SessionExpiryOptions> options,
    TimeProvider clock,
    ILogger<SessionExpiryWatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.Value.ExpiryCheckIntervalMs), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The watcher must survive a failed tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogCheckFailed(logger, ex);
            }
        }
    }

    internal async Task CheckOnceAsync(CancellationToken ct)
    {
        var open = openConnections.OpenSessions();
        if (open.Count == 0)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var rows = (await scope.ServiceProvider.GetRequiredService<ISessionExpirySource>()
            .LookupAsync([.. open.Select(s => s.SessionId.Value)], ct)).ToDictionary(r => r.SessionId);

        // Same rule as SessionAuthenticationHandler, which accepts a session only while ExpiresAt > now and it is not revoked.
        // A revoked row is ended too: if its SessionRevoked was lost, its connection is still closed. So is a session with
        // no row at all (an account deletion whose announcement was lost): an unknown session fails closed (INV-52).
        var now = clock.GetUtcNow();
        var events = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
        foreach (var session in open)
        {
            if (rows.TryGetValue(session.SessionId.Value, out var row) && row.RevokedAt is null && row.ExpiresAt > now)
            {
                continue;
            }

            try
            {
                // No token: a stopping host must not leave the session's connection open half-way through.
                await events.PublishAsync(new SessionRevoked(session.UserId, session.SessionId), CancellationToken.None);
            }
#pragma warning disable CA1031 // One failed publish must not leave the other ended sessions open; the next tick retries.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPublishFailed(logger, ex, session.SessionId.Value);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Session expiry check failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not announce ended session {SessionId}; its open connections stay open until the next check")]
    private static partial void LogPublishFailed(ILogger logger, Exception ex, Guid sessionId);
}
