using ChatServer.Shared.Events;

namespace ChatServer.Host.Infrastructure;

/// <summary>
/// Phase 1 dispatcher: resolves every <see cref="IIntegrationEventHandler{TEvent}"/> in the current scope
/// and runs them in order. All handlers run even if one fails; failures are rethrown together.
/// Phase 2 replaces this with a per-module transactional outbox (ADR-0006).
/// </summary>
internal sealed class InProcessIntegrationEventPublisher(IServiceProvider services, TimeProvider clock) : IIntegrationEventPublisher
{
    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        if (integrationEvent is IntegrationEvent { OccurredAt: var at } unstamped && at == default)
        {
            // `with` clones the runtime type, so the cast back to TEvent is safe.
            integrationEvent = (TEvent)(object)(unstamped with { OccurredAt = clock.GetUtcNow() });
        }

        List<Exception>? failures = null;
        foreach (var handler in services.GetServices<IIntegrationEventHandler<TEvent>>())
        {
            try
            {
                await handler.HandleAsync(integrationEvent, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                (failures ??= []).Add(ex);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException($"One or more handlers failed for {typeof(TEvent).Name}.", failures);
        }
    }
}
