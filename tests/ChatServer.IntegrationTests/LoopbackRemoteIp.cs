using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;

namespace ChatServer.IntegrationTests;

/// <summary>
/// TestServer leaves <c>Connection.RemoteIpAddress</c> null, while Kestrel always sets it.
/// This fills in loopback so tests see what production sees (session IP, INV-28).
/// </summary>
internal sealed class LoopbackRemoteIpStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress ??= IPAddress.Loopback;
            await nextMiddleware();
        });
        next(app);
    };
}
