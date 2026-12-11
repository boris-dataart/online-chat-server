using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Outbox;

/// <summary>What one retention sweep of one module did, and what it found that needs an operator.</summary>
/// <param name="OutboxRowsDeleted">Processed outbox rows older than <c>Outbox:RetentionHours</c> that were deleted.</param>
/// <param name="InboxMarkersDeleted">Inbox markers older than <c>Outbox:InboxRetentionHours</c> that were deleted.</param>
/// <param name="DeadRows">Outbox rows parked as dead. They are counted and reported, never deleted.</param>
/// <param name="Batches">Delete statements issued; a large backlog takes several, each of <c>Outbox:RetentionBatchSize</c> rows at most.</param>
public sealed record RetentionResult(int OutboxRowsDeleted, int InboxMarkersDeleted, long DeadRows, int Batches);

/// <summary>Deletes one module's expired outbox rows and inbox markers (ADR-0023). Tests call it directly with a controlled clock.</summary>
public interface IRetentionPurger
{
    /// <summary>The schema this purger cleans.</summary>
    string Schema { get; }

    Task<RetentionResult> PurgeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Bounded-batch retention for the module's <c>outbox_messages</c> and <c>inbox_messages</c> (whichever its context maps).
/// Only processed outbox rows are deleted: pending, in-flight and dead rows are kept, and dead rows are reported at Critical
/// level on every sweep until an operator deals with them. A marker outlives the row it guards because
/// <c>Outbox:InboxRetentionHours</c> is validated to exceed <c>Outbox:RetentionHours</c> plus the retry horizon (INV-97).
/// </summary>
public sealed partial class RetentionPurger<TContext>(
    IServiceScopeFactory scopes,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<RetentionPurger<TContext>> logger) : IRetentionPurger
    where TContext : DbContext
{
    public string Schema { get; } = SchemaOf(scopes);

    public async Task<RetentionResult> PurgeAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        var now = clock.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();

        int outboxDeleted = 0, inboxDeleted = 0, batches = 0;
        long dead = 0;

        if (db.Model.FindEntityType(typeof(OutboxMessage)) is { } outbox)
        {
            var table = Quote(outbox);
            var cutoff = now.AddHours(-o.RetentionHours);
#pragma warning disable EF1002, EF1003 // Schema and table come from the EF model; every value is a parameter.
            (outboxDeleted, var n) = await DeleteInBatchesAsync(
                db,
                $"DELETE FROM {table} WHERE id IN (SELECT id FROM {table} WHERE processed_at IS NOT NULL AND dead_at IS NULL " +
                "AND processed_at < {0} ORDER BY processed_at LIMIT {1})",
                cutoff,
                o.RetentionBatchSize,
                cancellationToken);
#pragma warning restore EF1002, EF1003
            batches += n;

            dead = await db.Set<OutboxMessage>().LongCountAsync(m => m.DeadAt != null, cancellationToken);
            if (dead > 0)
            {
                var oldest = await db.Set<OutboxMessage>().Where(m => m.DeadAt != null).MinAsync(m => m.DeadAt, cancellationToken);
                LogDeadRows(logger, Schema, dead, oldest);
            }
        }

        if (db.Model.FindEntityType(typeof(InboxMessage)) is { } inbox)
        {
            var table = Quote(inbox);
            var cutoff = now.AddHours(-o.InboxRetentionHours);
#pragma warning disable EF1002, EF1003
            (inboxDeleted, var n) = await DeleteInBatchesAsync(
                db,
                $"DELETE FROM {table} WHERE (event_id, handler) IN (SELECT event_id, handler FROM {table} " +
                "WHERE processed_at < {0} ORDER BY processed_at LIMIT {1})",
                cutoff,
                o.RetentionBatchSize,
                cancellationToken);
#pragma warning restore EF1002, EF1003
            batches += n;
        }

        if (outboxDeleted + inboxDeleted > 0)
        {
            LogPurged(logger, Schema, outboxDeleted, inboxDeleted);
        }

        return new RetentionResult(outboxDeleted, inboxDeleted, dead, batches);
    }

    private static async Task<(int Deleted, int Batches)> DeleteInBatchesAsync(
        DbContext db, string sql, DateTimeOffset cutoff, int batchSize, CancellationToken ct)
    {
        int deleted = 0, batches = 0;
        while (true)
        {
#pragma warning disable EF1002 // The caller builds sql from the EF model; the cutoff and batch size are parameters.
            var n = await db.Database.ExecuteSqlRawAsync(sql, [cutoff, batchSize], ct);
#pragma warning restore EF1002
            batches++;
            deleted += n;
            if (n < batchSize)
            {
                return (deleted, batches);
            }
        }
    }

    private static string Quote(Microsoft.EntityFrameworkCore.Metadata.IEntityType entity) => $"\"{entity.GetSchema()}\".\"{entity.GetTableName()}\"";

    private static string SchemaOf(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return db.Model.GetDefaultSchema() ?? throw new InvalidOperationException($"{typeof(TContext).Name} has no default schema.");
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Outbox of schema {Schema} holds {Count} dead row(s), the oldest parked at {Oldest}. Dead rows are never deleted automatically; an operator must inspect, fix and re-queue or remove them")]
    private static partial void LogDeadRows(ILogger logger, string schema, long count, DateTimeOffset? oldest);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention sweep of schema {Schema} deleted {OutboxRows} processed outbox row(s) and {InboxMarkers} inbox marker(s)")]
    private static partial void LogPurged(ILogger logger, string schema, int outboxRows, int inboxMarkers);
}

/// <summary>Runs the module's retention sweep every <c>Outbox:RetentionIntervalSeconds</c>, starting at startup.</summary>
public sealed partial class RetentionBackgroundService<TContext>(
    RetentionPurger<TContext> purger,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<RetentionBackgroundService<TContext>> logger) : BackgroundService
    where TContext : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.BackgroundEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.RetentionIntervalSeconds), clock);
        do
        {
            try
            {
                await purger.PurgeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed sweep (for example while the database restarts) is retried on the next tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex, purger.Schema);
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Retention sweep failed for schema {Schema}")]
    private static partial void LogSweepFailed(ILogger logger, Exception ex, string schema);
}
