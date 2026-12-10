using ChatServer.Modules.Messaging.Application;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Modules;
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
        services.AddScoped<IConversationAccessQuery, ConversationAccessQuery>();
        services.AddScoped<IIntegrationEventHandler<RoomDeleted>, RoomDeletedHandler>();
        return services;
    }
}
