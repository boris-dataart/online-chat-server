using System.Text.Json;
using ChatServer.Shared.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Outbox;

/// <summary>Drives delivery of one module's outbox. Tests call it directly with a controlled clock.</summary>
public interface IOutboxProcessor
{
    /// <summary>The schema whose outbox this processor drains.</summary>
    string Schema { get; }

    /// <summary>Delivers every due row. Returns how many rows were attempted.</summary>
    Task<int> ProcessDueAsync(CancellationToken cancellationToken);
}

/// <summary>
/// At-least-once delivery for one module's outbox (ADR-0015, INV-96). A claim (<c>FOR UPDATE SKIP LOCKED</c> plus a lock
/// token and expiry) lets the inline dispatcher and the polling loop run side by side without handling a row twice at once.
/// A failed row backs off exponentially, runs only its failed handlers on the next round, and is parked as dead after
/// <see cref="OutboxOptions.MaxAttempts"/>.
/// </summary>
public sealed partial class OutboxProcessor<TContext>(
    IServiceScopeFactory scopes,
    DurableEventRegistry registry,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<OutboxProcessor<TContext>> logger) : IOutboxProcessor
    where TContext : DbContext
{
    public string Schema { get; } = SchemaOf(scopes);

    public Task<int> ProcessDueAsync(CancellationToken cancellationToken) => RunAsync(null, cancellationToken);

    /// <summary>Delivers just these rows (the ones a request enqueued), if they are due.</summary>
    public Task<int> ProcessAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => RunAsync([.. ids], cancellationToken);

    /// <summary>Delay before the next round after <paramref name="attempt"/> failures; <paramref name="jitter"/> is in [-1, 1].</summary>
    public static TimeSpan Backoff(OutboxOptions o, int attempt, double jitter)
    {
        var exponent = Math.Min(Math.Max(attempt - 1, 0), 30);
        var ms = Math.Min((double)o.BackoffMaxMs, o.BackoffBaseMs * Math.Pow(2, exponent));
        ms *= 1 + (o.JitterFraction * Math.Clamp(jitter, -1, 1));
        return TimeSpan.FromMilliseconds(Math.Max(ms, 1));
    }

    private static string SchemaOf(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return db.Model.GetDefaultSchema() ?? throw new InvalidOperationException($"{typeof(TContext).Name} has no default schema.");
    }

    private async Task<int> RunAsync(Guid[]? ids, CancellationToken ct)
    {
        var attempted = 0;
        while (!ct.IsCancellationRequested)
        {
            var claimed = await ClaimAsync(ids, ct);
            if (claimed.Count == 0)
            {
                break;
            }

            foreach (var row in claimed)
            {
                await DeliverAsync(row, ct);
                attempted++;
            }
        }

        return attempted;
    }

    private async Task<List<OutboxMessage>> ClaimAsync(Guid[]? ids, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var entity = db.Model.FindEntityType(typeof(OutboxMessage))!;
        var table = $"\"{entity.GetSchema()}\".\"{entity.GetTableName()}\"";
        var now = clock.GetUtcNow();
        var token = Guid.NewGuid();
        var o = options.Value;
        var onlyIds = ids is null ? "" : "AND id = ANY({4}) ";

#pragma warning disable EF1002, EF1003 // Schema and table come from the EF model; every value is a parameter.
        await db.Database.ExecuteSqlRawAsync(
            $"UPDATE {table} SET locked_until = {{0}}, lock_token = {{1}} WHERE id IN (" +
            $"SELECT id FROM {table} WHERE processed_at IS NULL AND dead_at IS NULL AND next_attempt_at <= {{2}} " +
            $"AND (locked_until IS NULL OR locked_until <= {{2}}) {onlyIds}" +
            "ORDER BY seq LIMIT {3} FOR UPDATE SKIP LOCKED)",
            ids is null
                ? new object[] { now.AddSeconds(o.LockTimeoutSeconds), token, now, o.BatchSize }
                : [now.AddSeconds(o.LockTimeoutSeconds), token, now, o.BatchSize, ids],
            ct);
#pragma warning restore EF1002, EF1003

        return await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.LockToken == token).OrderBy(m => m.Seq).ToListAsync(ct);
    }

    private async Task DeliverAsync(OutboxMessage row, CancellationToken ct)
    {
        var type = registry.Resolve(row.Type);
        if (type is null)
        {
            LogUnknownType(logger, row.Type, row.Id);
            await FinishAsync(row, row.CompletedHandlers, "Unknown event type " + row.Type, dead: true);
            return;
        }

        IIntegrationEvent? integrationEvent;
        try
        {
            integrationEvent = DurableEventRegistry.Deserialize(type, row.Payload);
        }
        catch (JsonException ex)
        {
            LogUnreadable(logger, ex, row.Id);
            await FinishAsync(row, row.CompletedHandlers, "Unreadable payload: " + ex.Message, dead: true);
            return;
        }

        var completed = row.CompletedHandlers.ToList();
        List<string> errors = [];
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var method = DurableEventRegistry.HandleMethod(type);
            foreach (var handler in scope.ServiceProvider.GetServices(typeof(IIntegrationEventHandler<>).MakeGenericType(type)))
            {
                var key = handler!.GetType().FullName!;
                if (completed.Contains(key))
                {
                    continue;
                }

                try
                {
                    await (Task)method.Invoke(handler, [integrationEvent, ct])!;
                    completed.Add(key);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    var cause = ex is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : ex;
                    LogHandlerFailed(logger, cause, key, row.Type, row.Id);
                    errors.Add($"{key}: {cause.GetType().Name}: {cause.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down mid-delivery: keep the handlers that finished and free the claim, without counting an attempt.
            await ReleaseAsync(row, [.. completed]);
            throw;
        }

        await FinishAsync(row, [.. completed], errors.Count == 0 ? null : string.Join(" | ", errors), dead: false);
    }

    /// <summary>Persists the outcome. Deliberately ignores cancellation: handlers already ran, so their progress must be kept.</summary>
    private async Task FinishAsync(OutboxMessage row, string[] completed, string? error, bool dead)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var now = clock.GetUtcNow();
        var o = options.Value;
        // Only the current claim holder may write the outcome: a dispatcher whose claim expired (a handler ran longer than
        // LockTimeoutSeconds) and was taken over must not overwrite the newer claim's state (INV-96).
        var set = db.Set<OutboxMessage>().Where(m => m.Id == row.Id && m.LockToken == row.LockToken);

        if (error is null)
        {
            await set.ExecuteUpdateAsync(
                s => s.SetProperty(m => m.ProcessedAt, now).SetProperty(m => m.CompletedHandlers, completed)
                    .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null).SetProperty(m => m.LockToken, (Guid?)null)
                    .SetProperty(m => m.LastError, (string?)null),
                CancellationToken.None);
            return;
        }

        var attempts = row.Attempts + 1;
        if (dead || attempts >= o.MaxAttempts)
        {
            LogDead(logger, row.Id, row.Type, attempts);
            await set.ExecuteUpdateAsync(
                s => s.SetProperty(m => m.Attempts, attempts).SetProperty(m => m.DeadAt, now)
                    .SetProperty(m => m.CompletedHandlers, completed).SetProperty(m => m.LastError, error)
                    .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null).SetProperty(m => m.LockToken, (Guid?)null),
                CancellationToken.None);
            return;
        }

        var next = now + Backoff(o, attempts, (Random.Shared.NextDouble() * 2) - 1);
        await set.ExecuteUpdateAsync(
            s => s.SetProperty(m => m.Attempts, attempts).SetProperty(m => m.NextAttemptAt, next)
                .SetProperty(m => m.CompletedHandlers, completed).SetProperty(m => m.LastError, error)
                .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null).SetProperty(m => m.LockToken, (Guid?)null),
            CancellationToken.None);
    }

    private async Task ReleaseAsync(OutboxMessage row, string[] completed)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        await db.Set<OutboxMessage>().Where(m => m.Id == row.Id && m.LockToken == row.LockToken).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.CompletedHandlers, completed)
                .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null).SetProperty(m => m.LockToken, (Guid?)null),
            CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox handler {Handler} failed for {EventType} {EventId}; it will be retried")]
    private static partial void LogHandlerFailed(ILogger logger, Exception ex, string handler, string eventType, Guid eventId);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Outbox event {EventId} ({EventType}) gave up after {Attempts} attempts and is parked as dead")]
    private static partial void LogDead(ILogger logger, Guid eventId, string eventType, int attempts);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Outbox event {EventId} has an unknown type {EventType}")]
    private static partial void LogUnknownType(ILogger logger, string eventType, Guid eventId);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Outbox event {EventId} has an unreadable payload")]
    private static partial void LogUnreadable(ILogger logger, Exception ex, Guid eventId);
}
