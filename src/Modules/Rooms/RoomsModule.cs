using ChatServer.Modules.Rooms.Application;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Persistence;
using ChatServer.Shared.Sweeps;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.Modules.Rooms;

/// <summary>Rooms: catalog, membership, roles, bans, invitations. Owns schema <c>rooms</c>.</summary>
public static class RoomsModule
{
    public static IServiceCollection AddRoomsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<RoomsDbContext>(ModuleSchemas.Rooms);
        services.AddModuleOutbox<RoomsDbContext>(configuration);
        services.AddScoped<IRoomAccessQuery, RoomAccessQuery>();
        services.AddScoped<RoomPushes>();
        services.AddScoped<RoomsService>();
        services.AddScoped<IPresenceObserverSource, CoMemberPresenceObserverSource>();
        services.AddScoped<IRoomMemberQuery, RoomMemberQuery>();
        services.AddScoped<IIntegrationEventHandler<UserDeleted>, UserDeletedHandler>();
        services.AddDeletedUserSweep<RoomsDeletedUserSweep>(configuration);
        services.AddScoped<IIntegrationEventHandler<UserBanned>, UserBannedHandler>();
        return services;
    }
}
