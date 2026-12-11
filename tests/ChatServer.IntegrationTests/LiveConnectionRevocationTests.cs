using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;

namespace ChatServer.IntegrationTests;

/// <summary>INV-24 / INV-25 for connections that are already open: revoking a session closes its hub connections.</summary>
public sealed class LiveConnectionRevocationTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV24_sign_out_closes_that_sessions_open_connection_but_not_other_sessions()
    {
        var account = await NewAccountAsync();
        var tokenA = await SignInAsync(account);
        var tokenB = await SignInAsync(account);
        await using var a = await ConnectAsync(tokenA);
        await using var b = await ConnectAsync(tokenB);

        using var response = await SendAsync(HttpMethod.Post, "/api/identity/sign-out", tokenA);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await a.ClosedAsync();
        Assert.Equal(HubConnectionState.Disconnected, a.Connection.State);
        await Task.Delay(300, Ct);
        Assert.Equal(HubConnectionState.Connected, b.Connection.State);
    }

    [Fact]
    public async Task INV28_revoking_a_selected_session_closes_its_open_connection()
    {
        var account = await NewAccountAsync();
        var keep = await SignInAsync(account, "Keep/1");
        var victim = await SignInAsync(account, "Victim/1");
        var victimId = await fx.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_agent = 'Victim/1' AND user_id = $1", account.UserId);
        await using var victimHub = await ConnectAsync(victim);
        await using var keepHub = await ConnectAsync(keep);

        using var response = await SendAsync(HttpMethod.Delete, $"/api/identity/sessions/{victimId}", keep);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await victimHub.ClosedAsync();
        await Task.Delay(300, Ct);
        Assert.Equal(HubConnectionState.Connected, keepHub.Connection.State);
    }

    [Fact]
    public async Task INV25_deleting_the_account_closes_all_open_connections_and_presence_goes_offline()
    {
        var account = await NewAccountAsync();
        var tokenA = await SignInAsync(account);
        var tokenB = await SignInAsync(account);
        await using var a = await ConnectAsync(tokenA);
        await using var b = await ConnectAsync(tokenB);

        using var response = await SendAsync(HttpMethod.Delete, "/api/identity/account", tokenA, new { password = Password });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await a.ClosedAsync();
        await b.ClosedAsync();
        var presence = fx.Factory.Services.GetRequiredService<IPresenceTracker>();
        await WaitUntilAsync(() => presence.GetStatus(new UserId(account.UserId)) == PresenceStatus.Offline);
    }

    [Fact]
    public async Task A4_password_reset_closes_every_open_connection()
    {
        var account = await NewAccountAsync();
        var token = await SignInAsync(account);
        await using var hub = await ConnectAsync(token);
        (await PostAnonymousAsync("/api/identity/password-reset/request", new { email = account.Email })).Dispose();
        var resetToken = ResetTokenFor(account.Email);

        using var confirm = await PostAnonymousAsync("/api/identity/password-reset/confirm", new { token = resetToken, newPassword = "Reset-pass-123" });
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        await hub.ClosedAsync();
    }

    [Fact]
    public async Task A4_password_change_closes_other_sessions_connections_and_keeps_the_current_one()
    {
        var account = await NewAccountAsync();
        var current = await SignInAsync(account);
        var other = await SignInAsync(account);
        await using var currentHub = await ConnectAsync(current);
        await using var otherHub = await ConnectAsync(other);

        using var response = await SendAsync(HttpMethod.Post, "/api/identity/password/change", current,
            new { currentPassword = Password, newPassword = "Brand-new-pass1" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await otherHub.ClosedAsync();
        await Task.Delay(300, Ct);
        Assert.Equal(HubConnectionState.Connected, currentHub.Connection.State);
    }

    [Fact]
    public async Task A4_a_connection_whose_session_has_since_expired_is_still_closed_by_a_reset()
    {
        var account = await NewAccountAsync();
        var token = await SignInAsync(account);
        await using var hub = await ConnectAsync(token);
        await fx.ExecuteAsync("UPDATE identity.sessions SET expires_at = now() - interval '1 second' WHERE user_id = $1", account.UserId);
        (await PostAnonymousAsync("/api/identity/password-reset/request", new { email = account.Email })).Dispose();

        using var confirm = await PostAnonymousAsync("/api/identity/password-reset/confirm", new { token = ResetTokenFor(account.Email), newPassword = "Reset-pass-123" });
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        await hub.ClosedAsync();
    }

    // --- helpers ----------------------------------------------------------------------------------

    private sealed record Account(Guid UserId, string Email);

    private async Task<Account> NewAccountAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var email = $"live-{id}@example.test";
        using var response = await PostAnonymousAsync("/api/identity/register", new { email, username = "live" + id, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return new Account(await fx.ScalarAsync<Guid>("SELECT id FROM identity.users WHERE normalized_email = upper($1)", email), email);
    }

    private async Task<string> SignInAsync(Account account, string? userAgent = null)
    {
        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-in", UriKind.Relative))
        {
            Content = JsonContent.Create(new { email = account.Email, password = Password, keepSignedIn = true }),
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

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Add("Cookie", $"chat_session={token}");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, Ct);
    }

    private async Task<HttpResponseMessage> PostAnonymousAsync(string path, object body)
    {
        using var client = fx.Factory.CreateClient();
        return await client.PostAsJsonAsync(path, body, Ct);
    }

    private string ResetTokenFor(string email)
    {
        var outbox = fx.Factory.Services.GetRequiredService<ChatServer.Modules.Identity.Application.DevEmailOutbox>();
        var body = outbox.Messages.Last(m => m.To == email).Body;
        return System.Text.RegularExpressions.Regex.Match(body, "token=([A-Za-z0-9_-]+)").Groups[1].Value;
    }

    private async Task<LiveHub> ConnectAsync(string token)
    {
        var server = fx.Factory.Server;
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not met within 5 s.");
            await Task.Delay(50, Ct);
        }
    }

    private sealed class LiveHub(HubConnection connection, TaskCompletionSource closed) : IAsyncDisposable
    {
        public HubConnection Connection => connection;

        public async Task ClosedAsync()
            => await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
