namespace ChatServer.Shared.Events;

/// <summary>
/// Publishes <b>ephemeral</b> integration events (live state: presence, session revocation, message push) to in-process
/// handlers, synchronously. Durable events never go through here: they use the module's transactional outbox (ADR-0015).
/// </summary>
public interface IIntegrationEventPublisher
{
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IEphemeralIntegrationEvent;
}

public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IIntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken);
}
