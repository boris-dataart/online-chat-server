using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// Guards the wiring in the running Host: each Shared contract has exactly one owner, and each integration event
/// has exactly the handlers documented in docs/architecture/03-components.md. A duplicate registration, a module
/// quietly re-implementing another's contract, or a new event without a decision fails here.
/// </summary>
public sealed class CompositionTests(ChatServerFixture fx)
{
    private static readonly Dictionary<Type, string> SingleOwner = new()
    {
        [typeof(IUserDirectory)] = "ChatServer.Modules.Identity.Application.UserDirectory",
        [typeof(IDirectChatPolicy)] = "ChatServer.Modules.Social.Application.DirectChatPolicy",
        [typeof(IRoomAccessQuery)] = "ChatServer.Modules.Rooms.Application.RoomAccessQuery",
        [typeof(IRoomMemberQuery)] = "ChatServer.Modules.Rooms.Application.RoomMemberQuery",
        [typeof(IConversationAccessQuery)] = "ChatServer.Modules.Messaging.Application.ConversationAccessQuery",
        [typeof(IAttachmentCatalog)] = "ChatServer.Modules.Attachments.Application.AttachmentCatalog",
        [typeof(IPresenceTracker)] = "ChatServer.Modules.Presence.Domain.PresenceTracker",
        [typeof(IRealtimeNotifier)] = "ChatServer.Host.Realtime.HubRealtimeNotifier",
        [typeof(IIntegrationEventPublisher)] = "ChatServer.Host.Infrastructure.InProcessIntegrationEventPublisher",
        [typeof(IOpenConnectionSessions)] = "ChatServer.Host.Realtime.HubSessionRegistry",
    };

    private static readonly Dictionary<Type, string[]> Handlers = new()
    {
        [typeof(UserDeleted)] =
        [
            "ChatServer.Modules.Rooms.Application.UserDeletedHandler",
            "ChatServer.Modules.Social.Application.UserDeletedHandler",
        ],
        [typeof(PasswordResetRequested)] = ["ChatServer.Modules.Identity.Application.PasswordResetRequestedHandler"],
        [typeof(SessionRevoked)] = ["ChatServer.Host.Realtime.SessionRevokedHandler"],
        [typeof(RoomDeleted)] = ["ChatServer.Modules.Messaging.Application.RoomDeletedHandler"],
        [typeof(RoomMemberRemoved)] = ["ChatServer.Modules.Messaging.Application.RoomMemberRemovedHandler"],
        [typeof(UserBanned)] =
        [
            "ChatServer.Modules.Messaging.Application.DirectConversationStateNotifier",
            "ChatServer.Modules.Rooms.Application.UserBannedHandler",
        ],
        [typeof(FriendshipEnded)] = ["ChatServer.Modules.Messaging.Application.DirectConversationStateNotifier"],
        [typeof(ConversationDeleted)] =
        [
            "ChatServer.Modules.Attachments.Application.ConversationDeletedHandler",
            "ChatServer.Modules.Messaging.Application.ConversationDeletedFeedCloser",
        ],
        [typeof(MessageAttachmentsClaimed)] = ["ChatServer.Modules.Attachments.Application.MessageAttachmentsClaimedHandler"],
        [typeof(MessageDeleted)] = [],
        [typeof(PresenceChanged)] = ["ChatServer.Modules.Presence.Application.PresenceChangedHandler"],
    };

    [Fact]
    public async Task Each_shared_contract_has_exactly_one_implementation()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        foreach (var (contract, owner) in SingleOwner)
        {
            var implementations = scope.ServiceProvider.GetServices(contract).Select(s => s!.GetType().FullName).ToList();
            Assert.True(implementations.Count == 1 && implementations[0] == owner,
                $"{contract.Name}: expected only {owner}, found [{string.Join(", ", implementations)}]");
        }
    }

    [Fact]
    public async Task Presence_observers_come_from_Social_and_Rooms_only()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var sources = scope.ServiceProvider.GetServices<IPresenceObserverSource>().Select(s => s.GetType().FullName).Order().ToList();

        Assert.Equal(
            ["ChatServer.Modules.Rooms.Application.CoMemberPresenceObserverSource", "ChatServer.Modules.Social.Application.FriendsPresenceObserverSource"],
            sources);
    }

    [Fact]
    public async Task Each_integration_event_has_exactly_its_documented_handlers()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        foreach (var (eventType, expected) in Handlers)
        {
            var handlerType = typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);
            var actual = scope.ServiceProvider.GetServices(handlerType).Select(h => h!.GetType().FullName!).Order().ToArray();
            Assert.True(expected.Order().SequenceEqual(actual),
                $"{eventType.Name}: expected [{string.Join(", ", expected)}], found [{string.Join(", ", actual)}]");
        }
    }

    [Fact]
    public void Every_integration_event_is_listed_here()
    {
        var events = typeof(IIntegrationEvent).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIntegrationEvent).IsAssignableFrom(t))
            .Select(t => t.Name)
            .Order()
            .ToList();

        Assert.Equal(Handlers.Keys.Select(t => t.Name).Order().ToList(), events);
    }

    [Fact]
    public void Every_integration_event_is_either_durable_or_ephemeral_never_both()
    {
        var events = typeof(IIntegrationEvent).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIntegrationEvent).IsAssignableFrom(t));

        foreach (var type in events)
        {
            var durable = typeof(IDurableIntegrationEvent).IsAssignableFrom(type);
            var ephemeral = typeof(IEphemeralIntegrationEvent).IsAssignableFrom(type);
            Assert.True(durable ^ ephemeral, $"{type.Name} must be exactly one of durable (outbox) or ephemeral (in-process).");
        }
    }
}
