namespace ChatServer.Shared.Events;

/// <summary>
/// Publishes integration events to in-process handlers in other modules.
/// Phase 1: synchronous in-process dispatch after the publishing transaction commits.
/// Phase 2: transactional outbox per module (ADR-0006).
/// </summary>
public interface IIntegrationEventPublisher
{
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent;
}

public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IIntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken);
}
