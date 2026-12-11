using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-24, INV-26, ADR-0012: a session that expires naturally loses its open hub connection within one check interval,
/// while a session that has not expired is left alone. The clock is moved by hand; the check runs on a real 100 ms timer.
/// </summary>
public sealed class SessionExpiryConnectionTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    [Fact]
    public async Task INV24_a_session_that_expires_closes_its_open_connection_but_a_later_session_stays_open()
    {
        var clock = new ManualClock();
        await using var host = Host(clock);
        var email = await RegisterAsync(host);
        var expiring = await SignInAsync(host, email);
        await using var expiringHub = await ConnectAsync(host, expiring);

        clock.Advance(TimeSpan.FromDays(20));
        var later = await SignInAsync(host, email); // expires 20 days after the first one
        await using var laterHub = await ConnectAsync(host, later);

        clock.Advance(SessionLifetime - TimeSpan.FromDays(20) + TimeSpan.FromMinutes(1)); // past the first session's expires_at only

        await expiringHub.ClosedAsync();
        Assert.Equal(HubConnectionState.Disconnected, expiringHub.Connection.State);
        await Task.Delay(500, Ct); // several more checks
        Assert.Equal(HubConnectionState.Connected, laterHub.Connection.State);
    }

    [Fact]
    public async Task INV24_an_unexpired_session_is_never_closed_however_long_the_connection_has_been_idle()
    {
        var clock = new ManualClock();
        await using var host = Host(clock);
        var token = await SignInAsync(host, await RegisterAsync(host));
        await using var hub = await ConnectAsync(host, token);

        clock.Advance(SessionLifetime - TimeSpan.FromMinutes(1)); // INV-26: idleness alone never signs anyone out
        await Task.Delay(500, Ct);

        Assert.Equal(HubConnectionState.Connected, hub.Connection.State);
    }

    [Fact]
    public async Task INV25_a_connection_whose_session_row_is_gone_is_closed()
    {
        var clock = new ManualClock();
        await using var host = Host(clock);
        var email = await RegisterAsync(host);
        var token = await SignInAsync(host, email, "Doomed/1");
        var other = await SignInAsync(host, email);
        await using var hub = await ConnectAsync(host, token);
        await using var otherHub = await ConnectAsync(host, other);

        // The account's deletion removed this session's row but its announcement was lost: the open connection must still end.
        await fx.ExecuteAsync("DELETE FROM identity.sessions WHERE user_agent = 'Doomed/1' AND user_id = (SELECT id FROM identity.users WHERE normalized_email = upper($1))", email);

        await hub.ClosedAsync();
        await Task.Delay(500, Ct);
        Assert.Equal(HubConnectionState.Connected, otherHub.Connection.State);
    }

    [Fact]
    public async Task INV24_the_closed_connection_cannot_come_back_with_the_expired_cookie()
    {
        var clock = new ManualClock();
        await using var host = Host(clock);
        var token = await SignInAsync(host, await RegisterAsync(host));
        await using var hub = await ConnectAsync(host, token);

        clock.Advance(SessionLifetime + TimeSpan.FromMinutes(1));
        await hub.ClosedAsync();

        // The client's reconnect attempt is rejected with 401, which ends its reconnect loop (the web client signs out).
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/hubs/chat/negotiate?negotiateVersion=1", UriKind.Relative));
        request.Headers.Add("Cookie", $"chat_session={token}");
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- helpers ----------------------------------------------------------------------------------

    private AsyncHost Host(ManualClock clock)
        => new(fx.Isolated(clock, inline: true, settings: ("Sessions:ExpiryCheckIntervalMs", "100")));

    private static async Task<string> RegisterAsync(AsyncHost host)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var email = $"expiry-{id}@example.test";
        using var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/identity/register", new { email, username = "expiry" + id, password = Password }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return email;
    }

    private static async Task<string> SignInAsync(AsyncHost host, string email, string? userAgent = null)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-in", UriKind.Relative))
        {
            Content = JsonContent.Create(new { email, password = Password, keepSignedIn = true }),
        };
        if (userAgent is not null)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
        return cookie.Split(';')[0]["chat_session=".Length..];
    }

    private static async Task<LiveHub> ConnectAsync(AsyncHost host, string token)
    {
        var server = host.Factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/chat"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.Headers["Cookie"] = $"chat_session={token}";
            })
            .Build();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await connection.StartAsync(Ct);
        return new LiveHub(connection, closed);
    }

    private sealed class AsyncHost(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory => factory;

        public HttpClient CreateClient() => factory.CreateClient();

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }

    private sealed class LiveHub(HubConnection connection, TaskCompletionSource closed) : IAsyncDisposable
    {
        public HubConnection Connection => connection;

        public async Task ClosedAsync()
            => await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
