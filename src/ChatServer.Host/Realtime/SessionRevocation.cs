using ChatServer.Modules.Identity;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using Microsoft.AspNetCore.SignalR;

namespace ChatServer.Host.Realtime;

/// <summary>Records each hub connection under its session id for the connection's lifetime.</summary>
internal sealed class SessionTrackingHubFilter(HubSessionRegistry registry) : IHubFilter
{
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        if (context.Context.User is { } user && user.GetSessionId() is { } session && user.GetUserId() is { } owner)
        {
            registry.Register(session.Value, owner.Value, context.Context.ConnectionId, context.Context.Abort);
        }

        await next(context);
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        try
        {
            await next(context, exception);
        }
        finally
        {
            if (context.Context.User?.GetSessionId() is { } session)
            {
                registry.Unregister(session.Value, context.Context.ConnectionId);
            }
        }
    }
}

/// <summary>Closes the open connections of a session that Identity revoked or saw expire (INV-24, INV-25, ADR-0012).</summary>
internal sealed class SessionRevokedHandler(HubSessionRegistry registry) : IIntegrationEventHandler<SessionRevoked>
{
    public Task HandleAsync(SessionRevoked integrationEvent, CancellationToken cancellationToken)
    {
        registry.Revoke(integrationEvent.SessionId.Value);
        return Task.CompletedTask;
    }
}

internal static class SessionRevocationExtensions
{
    public static IServiceCollection AddSessionRevocation(this IServiceCollection services)
    {
        services.AddSingleton<HubSessionRegistry>();
        services.AddSingleton<IOpenConnectionSessions>(sp => sp.GetRequiredService<HubSessionRegistry>());
        services.AddScoped<IIntegrationEventHandler<SessionRevoked>, SessionRevokedHandler>();
        services.Configure<HubOptions>(o => o.AddFilter<SessionTrackingHubFilter>()); // Program.cs calls AddSignalR once
        services.AddSingleton<SessionTrackingHubFilter>();
        return services;
    }
}
