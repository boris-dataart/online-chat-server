using ChatServer.Modules.Social.Application;
using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Persistence;
using ChatServer.Shared.Sweeps;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.Modules.Social;

/// <summary>Social: friend requests, friendships, user-to-user bans. Owns schema <c>social</c>.</summary>
public static class SocialModule
{
    public static IServiceCollection AddSocialModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<SocialDbContext>(ModuleSchemas.Social);
        services.AddModuleOutbox<SocialDbContext>(configuration);
        services.AddScoped<IDirectChatPolicy, DirectChatPolicy>();
        services.AddScoped<SocialPushes>();
        services.AddScoped<SocialService>();
        services.AddScoped<IPresenceObserverSource, FriendsPresenceObserverSource>();
        services.AddScoped<IIntegrationEventHandler<UserDeleted>, UserDeletedHandler>();
        services.AddDeletedUserSweep<SocialDeletedUserSweep>(configuration);
        return services;
    }
}
