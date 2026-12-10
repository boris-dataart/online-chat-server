using ChatServer.Modules.Presence.Application;
using ChatServer.Modules.Presence.Domain;
using ChatServer.Modules.Presence.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Presence;

/// <summary>Presence: multi-tab online/AFK/offline aggregation. Owns (reserved) schema <c>presence</c>.</summary>
public static class PresenceModule
{
    public static IServiceCollection AddPresenceModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PresenceOptions>()
            .Bind(configuration.GetSection(PresenceOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PresenceOptions>, PresenceOptionsValidator>();

        services.AddModuleDbContext<PresenceDbContext>(ModuleSchemas.Presence);
        services.AddSingleton<PresenceTracker>();
        services.AddSingleton<IPresenceTracker>(sp => sp.GetRequiredService<PresenceTracker>());
        services.AddScoped<IIntegrationEventHandler<PresenceChanged>, PresenceChangedHandler>();
        services.AddHostedService<PresenceSweeper>();
        return services;
    }
}
