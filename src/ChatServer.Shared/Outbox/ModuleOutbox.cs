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
        => await EnqueueManyAsync([integrationEvent], cancellationToken);

    /// <summary>
    /// Like <see cref="EnqueueAsync"/> for many events in one round trip (a deleted room's members, ADR-0041). Rows are
    /// delivered after anything this scope enqueued earlier. Same rule: inside the transaction that makes the change.
    /// </summary>
    public async Task EnqueueManyAsync<TEvent>(IReadOnlyCollection<TEvent> integrationEvents, CancellationToken cancellationToken)
        where TEvent : IDurableIntegrationEvent
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Enqueue inside the transaction that makes the change, or the event is not atomic with it.");
        }

        if (integrationEvents.Count == 0)
        {
            return;
        }

        var rows = integrationEvents.Select(ToRow).ToList();
        db.Set<OutboxMessage>().AddRange(rows);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var row in rows)
        {
            db.Entry(row).State = EntityState.Detached;
            _enqueued.Add(row.Id);
        }
    }

    private OutboxMessage ToRow<TEvent>(TEvent integrationEvent)
        where TEvent : IDurableIntegrationEvent
    {
        if (integrationEvent is IntegrationEvent { OccurredAt: var at } unstamped && at == default)
        {
            // `with` clones the runtime type, so the cast back to TEvent is safe.
            integrationEvent = (TEvent)(object)(unstamped with { OccurredAt = clock.GetUtcNow() });
        }

        return new OutboxMessage
        {
            Id = integrationEvent.EventId,
            Type = DurableEventRegistry.NameOf(integrationEvent.GetType()),
            Payload = DurableEventRegistry.Serialize(integrationEvent),
            OccurredAt = integrationEvent.OccurredAt,
            NextAttemptAt = clock.GetUtcNow(),
        };
    }

    /// <summary>
    /// Delivers what this scope enqueued, after the transaction committed, for at most half of <c>Outbox:LockTimeoutSeconds</c>. It never throws and ignores the request's
    /// cancellation: the rows are durable, a failure only means "later", and a client that disconnects after the
    /// commit must not delay the cleanup (INV-25, INV-70).
    /// </summary>
    public Task DispatchAsync() => DispatchCoreAsync(CancellationToken.None);

    /// <summary>
    /// <see cref="DispatchAsync"/> for an event handler that dispatches what it enqueued (ADR-0041). Pass the handler's own
    /// token: this nested dispatch then ends when the outer dispatch's budget does, instead of opening a fresh budget of
    /// its own. Never pass a request token.
    /// </summary>
    public Task DispatchWithinAsync(CancellationToken handlerCancellation) => DispatchCoreAsync(handlerCancellation);

    private async Task DispatchCoreAsync(CancellationToken handlerCancellation)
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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(handlerCancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.Value.LockTimeoutSeconds / 2.0)));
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
