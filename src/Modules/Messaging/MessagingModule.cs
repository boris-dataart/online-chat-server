using ChatServer.Modules.Messaging.Application;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.Modules.Messaging;

/// <summary>Messaging: conversations (room + direct), messages, replies, edits, read markers. Owns schema <c>messaging</c>.</summary>
public static class MessagingModule
{
    public static IServiceCollection AddMessagingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<MessagingDbContext>(ModuleSchemas.Messaging);
        services.AddModuleOutbox<MessagingDbContext>(configuration);
        services.AddScoped<IConversationAccessQuery, ConversationAccessQuery>();
        services.AddSingleton(sp => new UnreadPushCoalescer(sp.GetRequiredService<TimeProvider>(), RoomUnreadPushService.Window));
        services.AddHostedService<RoomUnreadPushService>();
        services.AddScoped<MessageService>();
        services.AddScoped<FormerContactsService>();
        services.AddScoped<IIntegrationEventHandler<RoomDeleted>, RoomDeletedHandler>();
        services.AddScoped<IIntegrationEventHandler<ConversationDeleted>, ConversationDeletedFeedCloser>();
        services.AddScoped<IIntegrationEventHandler<RoomMemberRemoved>, RoomMemberRemovedHandler>();
        services.AddScoped<DirectConversationStateNotifier>();
        services.AddScoped<IIntegrationEventHandler<UserBanned>>(sp => sp.GetRequiredService<DirectConversationStateNotifier>());
        services.AddScoped<IIntegrationEventHandler<FriendshipEnded>>(sp => sp.GetRequiredService<DirectConversationStateNotifier>());
        return services;
    }
}
