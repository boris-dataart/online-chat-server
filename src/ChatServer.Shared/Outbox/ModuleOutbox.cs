using ChatServer.Shared.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Outbox;

/// <summary>
/// The publishing side of the outbox (ADR-0015). <see cref="EnqueueAsync"/> writes the event row through the module's own
/// DbContext, so call it <b>inside the transaction that makes the change</b>: both commit or neither does (INV-95).
/// After the commit, <see cref="DispatchAsync"/> delivers the rows right away; if that fails or the process dies,
/// the background dispatcher delivers them later.
/// </summary>
public sealed partial class ModuleOutbox<TContext>(
    TContext db,
    OutboxProcessor<TContext> processor,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<ModuleOutbox<TContext>> logger)
    where TContext : DbContext
{
    private readonly List<Guid> _enqueued = [];

    public async Task EnqueueAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IDurableIntegrationEvent
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Enqueue inside the transaction that makes the change, or the event is not atomic with it.");
        }

        if (integrationEvent is IntegrationEvent { OccurredAt: var at } unstamped && at == default)
        {
            // `with` clones the runtime type, so the cast back to TEvent is safe.
            integrationEvent = (TEvent)(object)(unstamped with { OccurredAt = clock.GetUtcNow() });
        }

        var row = new OutboxMessage
        {
            Id = integrationEvent.EventId,
            Type = DurableEventRegistry.NameOf(integrationEvent.GetType()),
            Payload = DurableEventRegistry.Serialize(integrationEvent),
            OccurredAt = integrationEvent.OccurredAt,
            NextAttemptAt = clock.GetUtcNow(),
        };
        db.Set<OutboxMessage>().Add(row);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(row).State = EntityState.Detached;
        _enqueued.Add(row.Id);
    }

    /// <summary>
    /// Delivers what this scope enqueued, after the transaction committed, for at most half of <c>Outbox:LockTimeoutSeconds</c>. It never throws and ignores the request's
    /// cancellation: the rows are durable, a failure only means "later", and a client that disconnects after the
    /// commit must not delay the cleanup (INV-25, INV-70).
    /// </summary>
    public async Task DispatchAsync()
    {
        if (_enqueued.Count == 0)
        {
            return;
        }

        var ids = _enqueued.ToArray();
        _enqueued.Clear();
        if (!options.Value.InlineDispatch)
        {
            return;
        }

        // Bounded: a hung handler must not hold the request. Half the claim timeout leaves the rest to the background
        // dispatcher well before the claim would expire; whatever is unfinished is released and retried there.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, options.Value.LockTimeoutSeconds / 2.0)));
        try
        {
            await processor.ProcessAsync(ids, deadline.Token);
        }
#pragma warning disable CA1031 // Nothing here may fail the caller: the rows stay in the outbox and are retried.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogInlineFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inline outbox dispatch failed; the background dispatcher will retry")]
    private static partial void LogInlineFailed(ILogger logger, Exception ex);
}
