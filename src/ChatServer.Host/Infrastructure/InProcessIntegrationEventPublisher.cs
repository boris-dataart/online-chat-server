using ChatServer.Shared.Events;

namespace ChatServer.Host.Infrastructure;

/// <summary>
/// Dispatcher for ephemeral events (presence, session revocation, message push): resolves every
/// <see cref="IIntegrationEventHandler{TEvent}"/> in the current scope and runs them in order. All handlers run even if
/// one fails; failures are rethrown together. Durable events use the per-module outbox instead (ADR-0015).
/// </summary>
internal sealed class InProcessIntegrationEventPublisher(IServiceProvider services, TimeProvider clock) : IIntegrationEventPublisher
{
    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IEphemeralIntegrationEvent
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
