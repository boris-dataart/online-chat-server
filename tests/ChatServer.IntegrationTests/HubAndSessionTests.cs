using System.Net;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>Hub lifecycle skeleton + server-side session auth (ADR-0004, ADR-0005).</summary>
public sealed class HubAndSessionTests(ChatServerFixture fx)
{
    [Fact]
    public async Task Hub_rejects_anonymous_connections()
    {
        await using var connection = Connect(token: null);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task Hub_connection_drives_presence_online_then_offline()
    {
        var (userId, _, token) = await fx.CreateUserWithSessionAsync();
        var presence = fx.Factory.Services.GetRequiredService<IPresenceTracker>();
        var user = new UserId(userId);

        await using var connection = Connect(token);
        await connection.StartAsync(TestContext.Current.CancellationToken);
        // StartAsync completes at the handshake; OnConnectedAsync runs right after on the server.
        await WaitUntilAsync(() => presence.GetStatus(user) == PresenceStatus.Online);

        await connection.InvokeAsync("ReportActivity", TestContext.Current.CancellationToken);
        await connection.StopAsync(TestContext.Current.CancellationToken);

        await WaitUntilAsync(() => presence.GetStatus(user) == PresenceStatus.Offline);
    }

    [Fact]
    public async Task INV24_revoked_session_is_rejected_while_other_sessions_stay_valid()
    {
        var (userId, sessionA, tokenA) = await fx.CreateUserWithSessionAsync();
        var (_, _, tokenB) = await fx.CreateUserWithSessionAsync();

        await fx.ExecuteAsync("UPDATE identity.sessions SET revoked_at = now() WHERE id = $1", sessionA);

        await using var revoked = Connect(tokenA);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => revoked.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);

        await using var other = Connect(tokenB);
        await other.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HubConnectionState.Connected, other.State);
        Assert.NotEqual(Guid.Empty, userId);
    }

    [Fact]
    public async Task INV52_joining_an_unknown_conversation_is_refused()
    {
        var (_, _, token) = await fx.CreateUserWithSessionAsync();
        await using var connection = Connect(token);
        await connection.StartAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<HubException>(
            () => connection.InvokeAsync("JoinConversation", Guid.CreateVersion7(), TestContext.Current.CancellationToken));
    }

    private HubConnection Connect(string? token)
    {
        var server = fx.Factory.Server;
        return new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/chat"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                if (token is not null)
                {
                    o.Headers["Cookie"] = $"chat_session={token}";
                }
            })
            .Build();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not met within 5 s.");
            await Task.Delay(50);
        }
    }
}
