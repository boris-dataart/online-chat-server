using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Modules.Identity.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-28 / spec §2.2.4: a sign-in whose cookie the browser refuses leaves a session that never authenticates a request.
/// The sweep deletes it after the TTL; a session used even once, and the current session, are never removed.
/// The Host's polling loop is off in tests (<c>Sessions:UnusedSweepEnabled=false</c>), so each test drives one sweep by hand.
/// </summary>
public sealed class UnusedSessionSweepTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV28_unused_session_is_removed()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        _ = await SignInAsync(email, "Refused/1");
        await AgeAsync(name, "Refused/1", TimeSpan.FromMinutes(11));

        await SweepAsync();

        Assert.Equal(0L, await CountAsync(name, "Refused/1"));
    }

    [Fact]
    public async Task INV28_an_unused_session_younger_than_the_ttl_is_kept()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        _ = await SignInAsync(email, "Fresh/1");
        await AgeAsync(name, "Fresh/1", TimeSpan.FromMinutes(9));

        await SweepAsync();

        Assert.Equal(1L, await CountAsync(name, "Fresh/1"));
    }

    [Fact]
    public async Task INV28_sign_in_itself_does_not_count_as_use()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        _ = await SignInAsync(email, "SignInOnly/1");

        Assert.True(await fx.ScalarAsync<bool>(
            $"SELECT last_seen_at <= created_at FROM identity.sessions s WHERE {Where}", name, "SignInOnly/1"));
    }

    [Fact]
    public async Task INV28_a_session_used_once_within_five_minutes_is_kept()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email, "Used/1");

        using (var me = await GetAsync("/api/identity/me", token))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        // The first authenticated request must leave a mark even though it comes well inside the 5-minute last-seen granularity.
        Assert.True(await fx.ScalarAsync<bool>($"SELECT last_seen_at > created_at FROM identity.sessions s WHERE {Where}", name, "Used/1"));

        await AgeBothAsync(name, "Used/1", TimeSpan.FromMinutes(11));
        await SweepAsync();

        Assert.Equal(1L, await CountAsync(name, "Used/1"));
        using var again = await GetAsync("/api/identity/me", token);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task INV28_the_current_session_is_never_removed_and_the_list_keeps_real_sessions_only()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var current = await SignInAsync(email, "Current/1");
        _ = await SignInAsync(email, "Refused/1");
        using (var warm = await GetAsync("/api/identity/me", current))
        {
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        Assert.True(await fx.ScalarAsync<bool>($"SELECT last_seen_at > created_at FROM identity.sessions s WHERE {Where}", name, "Current/1"));
        await AgeAsync(name, "Refused/1", TimeSpan.FromMinutes(11));
        await AgeBothAsync(name, "Current/1", TimeSpan.FromMinutes(11));
        await SweepAsync();

        using var response = await GetAsync("/api/identity/sessions", current);
        var list = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal("Current/1", list[0].GetProperty("userAgent").GetString());
        Assert.True(list[0].GetProperty("isCurrent").GetBoolean());
    }

    [Fact]
    public async Task INV28_a_revoked_unused_session_is_left_alone()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        _ = await SignInAsync(email, "Revoked/1");
        await AgeAsync(name, "Revoked/1", TimeSpan.FromMinutes(11));
        await fx.ExecuteAsync($"UPDATE identity.sessions s SET revoked_at = now() WHERE {Where}", name, "Revoked/1");

        await SweepAsync();

        Assert.Equal(1L, await CountAsync(name, "Revoked/1"));
    }

    [Fact]
    public async Task INV28_the_sweep_removes_every_unused_session_across_batches()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        for (var i = 0; i < 7; i++)
        {
            _ = await SignInAsync(email, $"Bulk/{i}");
        }

        await fx.ExecuteAsync(
            "UPDATE identity.sessions s SET created_at = now() - interval '11 minutes', last_seen_at = now() - interval '11 minutes' " +
            "WHERE s.user_agent LIKE 'Bulk/%' AND s.user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))",
            name);

        await SweepAsync(batchSize: 3);

        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.sessions s WHERE s.user_agent LIKE 'Bulk/%' AND s.user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))", name));
    }

    // --- helpers ---------------------------------------------------------------------------------------

    private const string Where =
        "s.user_agent = $2 AND s.user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))";

    [Fact]
    public async Task INV28_sessions_and_reset_tokens_closed_longer_than_the_retention_are_purged_and_live_ones_kept()
    {
        var (user, live, token) = await fx.CreateUserWithSessionAsync();
        var revokedLongAgo = await SeedSessionAsync(user, "now() - interval '30 days'", "now() + interval '1 day'", "now() - interval '25 hours'");
        var expiredLongAgo = await SeedSessionAsync(user, "now() - interval '40 days'", "now() - interval '25 hours'", null);
        var revokedRecently = await SeedSessionAsync(user, "now() - interval '2 days'", "now() + interval '1 day'", "now() - interval '1 hour'");
        var expiredRecently = await SeedSessionAsync(user, "now() - interval '2 days'", "now() - interval '1 hour'", null);
        var oldToken = await SeedResetTokenAsync(user, "now() - interval '25 hours'");
        var usedLongAgo = await SeedResetTokenAsync(user, "now() + interval '1 hour'", usedAt: "now() - interval '25 hours'");
        var liveToken = await SeedResetTokenAsync(user, "now() + interval '1 hour'");

        await fx.Factory.Services.GetServices<IHostedService>().OfType<UnusedSessionSweeper>().Single().PurgeClosedAsync(Ct);

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE id = ANY($1)", new[] { revokedLongAgo, expiredLongAgo }));
        Assert.Equal(3L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.sessions WHERE id = ANY($1)", new[] { live, revokedRecently, expiredRecently }));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.password_reset_tokens WHERE id = ANY($1)", new[] { oldToken, usedLongAgo }));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.password_reset_tokens WHERE id = $1", liveToken));

        using var me = await GetAsync("/api/identity/me", token); // the live session still signs in
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    private async Task<Guid> SeedSessionAsync(Guid user, string createdAt, string expiresAt, string? revokedAt)
    {
        var id = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO identity.sessions (id, user_id, token_hash, is_persistent, created_at, last_seen_at, expires_at, revoked_at) " +
            $"VALUES ($1, $2, $3, true, {createdAt}, {createdAt}, {expiresAt}, {revokedAt ?? "NULL"})",
            id, user, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        return id;
    }

    private async Task<Guid> SeedResetTokenAsync(Guid user, string expiresAt, string? usedAt = null)
    {
        var id = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO identity.password_reset_tokens (id, user_id, token_hash, created_at, expires_at, used_at) " +
            $"VALUES ($1, $2, $3, now() - interval '2 days', {expiresAt}, {usedAt ?? "NULL"})",
            id, user, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        return id;
    }

    private Task<int> SweepAsync(int batchSize = UnusedSessionSweeper.DefaultBatchSize)
        => fx.Factory.Services.GetServices<IHostedService>().OfType<UnusedSessionSweeper>().Single().SweepOnceAsync(Ct, batchSize);

    /// <summary>Moves both timestamps back, so the row looks as old as a session that was never used.</summary>
    private Task AgeAsync(string name, string agent, TimeSpan by)
        => fx.ExecuteAsync(
            $"UPDATE identity.sessions s SET created_at = now() - make_interval(secs => {by.TotalSeconds:0}), last_seen_at = now() - make_interval(secs => {by.TotalSeconds:0}) WHERE {Where}",
            name, agent);

    /// <summary>Moves both timestamps back by the same amount, keeping the gap a real first use left between them.</summary>
    private Task AgeBothAsync(string name, string agent, TimeSpan by)
        => fx.ExecuteAsync(
            $"UPDATE identity.sessions s SET created_at = created_at - make_interval(secs => {by.TotalSeconds:0}), last_seen_at = last_seen_at - make_interval(secs => {by.TotalSeconds:0}) WHERE {Where}", name, agent);

    private Task<long> CountAsync(string name, string agent)
        => fx.ScalarAsync<long>($"SELECT count(*) FROM identity.sessions s WHERE {Where}", name, agent);

    private static (string Email, string Name) NewIdentity()
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        return ($"sweep-{id}@example.test", "sweep" + id);
    }

    private async Task RegisterAsync(string email, string username)
    {
        using var client = fx.Factory.CreateClient();
        using var response = await client.PostAsJsonAsync(new Uri("/api/identity/register", UriKind.Relative), new { email, username, password = Password }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<string> SignInAsync(string email, string userAgent)
    {
        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-in", UriKind.Relative))
        {
            Content = JsonContent.Create(new { email, password = Password, keepSignedIn = true }),
        };
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
        return cookie.Split(';')[0]["chat_session=".Length..];
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string token)
    {
        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("Cookie", $"chat_session={token}");
        return await client.SendAsync(request, Ct);
    }
}
