using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace ChatServer.LoadTests;

/// <summary>A user the harness registered. <see cref="Cookie"/> is the raw session token once signed in.</summary>
internal sealed class LoadUser(Guid id, string username, string email, string password)
{
    public Guid Id { get; } = id;

    public string Username { get; } = username;

    public string Email { get; } = email;

    public string Password { get; } = password;

    public string? Cookie { get; set; }
}

/// <summary>
/// Thin HTTP + SignalR client for the live server. The session cookie is marked <c>Secure</c> by the server, and a plain
/// <c>http://localhost</c> cookie jar would refuse to send it back, so cookies are handled by hand (header on every request and on
/// the hub handshake), exactly the token a browser would present.
/// </summary>
internal sealed class LoadApi : IDisposable
{
    private const string CookieName = "chat_session";
    private const string Password = "Load-test-pw-1!";

    private readonly HttpClient _http;

    public LoadApi(Uri baseUrl)
    {
        BaseUrl = baseUrl;
        var handler = new SocketsHttpHandler { UseCookies = false, MaxConnectionsPerServer = 512, PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
        _http = new HttpClient(handler) { BaseAddress = baseUrl, Timeout = TimeSpan.FromSeconds(60) };
    }

    public Uri BaseUrl { get; }

    /// <summary>Short random id so repeated runs against one database never collide on unique email/username/room name.</summary>
    public static string NewRunId() => Guid.NewGuid().ToString("N")[..8];

    public async Task<LoadUser[]> RegisterManyAsync(string runId, string tag, int count, CancellationToken ct)
    {
        var users = new LoadUser[count];
        await Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct }, async (i, token) =>
        {
            users[i] = await RegisterAsync(runId, tag, i, token);
        });
        return users;
    }

    public async Task<LoadUser> RegisterAsync(string runId, string tag, int index, CancellationToken ct)
    {
        var name = $"lt{runId}{tag}{index}";
        var email = $"{name}@load.test";
        using var response = await _http.PostAsJsonAsync("/api/identity/register", new { email, username = name, password = Password }, ct);
        await EnsureSuccessAsync(response, "register", ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return new LoadUser(body.GetProperty("userId").GetGuid(), name, email, Password);
    }

    public async Task SignInAsync(LoadUser user, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("/api/identity/sign-in", new { email = user.Email, password = user.Password, keepSignedIn = false }, ct);
        await EnsureSuccessAsync(response, "sign-in", ct);
        user.Cookie = ExtractSessionToken(response);
    }

    public async Task SignInManyAsync(IEnumerable<LoadUser> users, CancellationToken ct)
        => await Parallel.ForEachAsync(users, new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct }, async (u, token) => await SignInAsync(u, token));

    public async Task<JsonElement> SendJsonAsync(HttpMethod method, string path, LoadUser user, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{CookieName}={user.Cookie ?? throw new InvalidOperationException("User is not signed in.")}");
        // Body-less POSTs (room join, friend-request accept) are refused without this marker (INV-24, ADR-0029).
        request.Headers.Add("X-Requested-With", "chat-web");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await _http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, $"{method} {path}", ct);
        return response.Content.Headers.ContentLength is 0 || response.StatusCode == System.Net.HttpStatusCode.NoContent
            ? default
            : await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    public HubConnection BuildHub(LoadUser user)
    {
        var cookie = $"{CookieName}={user.Cookie ?? throw new InvalidOperationException("User is not signed in.")}";
        return new HubConnectionBuilder()
            .WithUrl(new Uri(BaseUrl, "/hubs/chat"), o => o.Headers["Cookie"] = cookie)
            .Build(); // no automatic reconnect: a dropped connection is a failure the scenario must see
    }

    public void Dispose() => _http.Dispose();

    private static string ExtractSessionToken(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var header in cookies)
            {
                var first = header.Split(';', 2)[0];
                if (first.StartsWith(CookieName + "=", StringComparison.Ordinal))
                {
                    return first[(CookieName.Length + 1)..];
                }
            }
        }

        throw new InvalidOperationException("Sign-in did not return a session cookie.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string what, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        var hint = response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
            ? " (the server's per-IP limit on authentication endpoints is on; start it with docker-compose.loadtest.yml)"
            : string.Empty;
        throw new HttpRequestException($"{what} → {(int)response.StatusCode} {text[..Math.Min(text.Length, 200)]}{hint}");
    }
}
