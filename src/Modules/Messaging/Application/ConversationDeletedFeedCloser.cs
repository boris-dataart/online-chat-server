using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// INV-68: when a conversation is deleted, open tabs are told and dropped from its group. <see cref="RoomMemberRemoved"/>
/// arrives later (ADR-0029 §3) and finds no conversation, so it cannot do that. Pushing twice is harmless, so this needs no
/// inbox; a failure is retried by the outbox with the other handlers of the event left alone.
/// </summary>
internal sealed class ConversationDeletedFeedCloser(IRealtimeNotifier notifier) : IIntegrationEventHandler<ConversationDeleted>
{
    public const string PushName = "ConversationDeleted";

    public async Task HandleAsync(ConversationDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var id = integrationEvent.ConversationId;
        await notifier.ToConversationAsync(id, PushName, new ConversationChangedPush(id.Value), cancellationToken);
        await notifier.CloseConversationAsync(id, cancellationToken);
    }
}
