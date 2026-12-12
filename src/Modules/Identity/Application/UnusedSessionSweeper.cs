using ChatServer.Modules.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity.Application;

/// <summary>
/// Deletes sessions that never authenticated a request within <see cref="SessionSweepOptions.UnusedSessionTtlMinutes"/> of
/// sign-in (spec §2.2.4, INV-28). A browser that refuses the <c>Secure</c> cookie still gets a successful sign-in response, so the
/// row is left behind and would show on the Sessions screen as a browser the user never used.
/// "Used" is <c>last_seen_at &gt; created_at</c>: sign-in does not move it, the authentication handler's first request does.
/// Such a session has never carried a request or a hub connection, so there is nothing to announce or close (INV-24).
/// The same tick deletes sessions revoked or expired, and reset tokens used or expired, more than
/// <see cref="SessionSweepOptions.ClosedRetentionHours"/> ago (<see cref="PurgeClosedAsync"/>): nothing reads them, and the
/// expiry watcher already treats a missing session as closed.
/// </summary>
internal sealed partial class UnusedSessionSweeper(
    IServiceScopeFactory scopes,
    IOptions<SessionSweepOptions> options,
    TimeProvider clock,
    ILogger<UnusedSessionSweeper> logger) : BackgroundService
{
    /// <summary>Rows deleted per statement, so one tick never holds a long lock or builds a huge id list.</summary>
    internal const int DefaultBatchSize = 500;

    /// <summary>Batches per tick. The next tick continues, so a backlog is worked off without starving other work.</summary>
    internal const int MaxBatchesPerSweep = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.UnusedSweepEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.UnusedSweepIntervalSeconds), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SweepOnceAsync(stoppingToken);
                await PurgeClosedAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The sweep must survive a failed tick; the next one retries.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex);
            }
        }
    }

    /// <summary>Deletes up to <see cref="MaxBatchesPerSweep"/> batches of unused sessions and returns how many rows went.</summary>
    internal async Task<int> SweepOnceAsync(CancellationToken ct, int batchSize = DefaultBatchSize)
    {
        var cutoff = clock.GetUtcNow() - TimeSpan.FromMinutes(options.Value.UnusedSessionTtlMinutes);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var total = 0;
        for (var batch = 0; batch < MaxBatchesPerSweep; batch++)
        {
            // The delete repeats the predicate, so a session that authenticated a request after the id query is kept.
            var ids = await db.Sessions.AsNoTracking()
                .Where(s => s.RevokedAt == null && s.LastSeenAt <= s.CreatedAt && s.CreatedAt <= cutoff)
                .OrderBy(s => s.CreatedAt)
                .Select(s => s.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (ids.Count == 0)
            {
                break;
            }

            var deleted = await db.Sessions
                .Where(s => ids.Contains(s.Id) && s.RevokedAt == null && s.LastSeenAt <= s.CreatedAt)
                .ExecuteDeleteAsync(ct);
            total += deleted;
            if (ids.Count < batchSize)
            {
                break;
            }
        }

        if (total > 0)
        {
            LogSwept(logger, total);
        }

        return total;
    }

    /// <summary>
    /// Deletes, in batches, sessions revoked or expired and reset tokens used or expired more than
    /// <see cref="SessionSweepOptions.ClosedRetentionHours"/> ago. Returns how many rows went.
    /// </summary>
    internal async Task<int> PurgeClosedAsync(CancellationToken ct, int batchSize = DefaultBatchSize)
    {
        var closedBefore = clock.GetUtcNow() - TimeSpan.FromHours(options.Value.ClosedRetentionHours);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var total = 0;
        for (var batch = 0; batch < MaxBatchesPerSweep; batch++)
        {
            var ids = await db.Sessions.AsNoTracking()
                .Where(s => s.ExpiresAt <= closedBefore || s.RevokedAt <= closedBefore)
                .Select(s => s.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            var tokens = await db.PasswordResetTokens.AsNoTracking()
                .Where(t => t.ExpiresAt <= closedBefore || t.UsedAt <= closedBefore)
                .Select(t => t.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (ids.Count == 0 && tokens.Count == 0)
            {
                break;
            }

            total += await db.Sessions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct);
            total += await db.PasswordResetTokens.Where(t => tokens.Contains(t.Id)).ExecuteDeleteAsync(ct);
            if (ids.Count < batchSize && tokens.Count < batchSize)
            {
                break;
            }
        }

        if (total > 0)
        {
            LogPurged(logger, total);
        }

        return total;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} long-closed session(s) and expired reset token(s)")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} session(s) that never authenticated a request")]
    private static partial void LogSwept(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unused-session sweep failed")]
    private static partial void LogSweepFailed(ILogger logger, Exception ex);
}
