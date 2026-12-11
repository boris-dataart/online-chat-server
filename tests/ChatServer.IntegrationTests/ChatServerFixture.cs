using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(ChatServer.IntegrationTests.ChatServerFixture))]

// Several tests start their own Host on this one database and assert on what its handlers saw. The outbox delivers every due
// row to whichever Host asks first, so tests that run side by side could take each other's rows. They run one at a time.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]

namespace ChatServer.IntegrationTests;

/// <summary>
/// One PostgreSQL container + one in-memory Host for the whole test assembly.
/// The Host applies every module's migrations on startup, exactly as in production.
/// </summary>
public sealed class ChatServerFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("chat")
        .WithUsername("chat")
        .WithPassword("chat")
        .Build();

    public string AttachmentRoot { get; } = Path.Combine(Path.GetTempPath(), "chat-it", Guid.NewGuid().ToString("N"));

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public string ConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:Chat", ConnectionString);
            b.UseSetting("Attachments:RootPath", AttachmentRoot);
            // Delivery is inline after each commit. The polling loop stays off so tests that assert on pending outbox rows are deterministic;
            // OutboxTests starts it explicitly.
            b.UseSetting("Outbox:BackgroundEnabled", "false");
            // Mail stays in memory (DevEmailOutbox); the real SMTP path has its own tests (EmailDeliveryTests).
            b.UseSetting("Email:Provider", "Dev");
            b.UseSetting("Email:From", "Chat <no-reply@chat.test>");
            b.UseSetting("Email:PublicBaseUrl", "https://chat.test");
            // Every test signs in from loopback; AuthRateLimitingTests switches the limiter on with small limits (INV-98).
            b.UseSetting("RateLimiting:Enabled", "false");
            // Likewise the per-account sign-in brake (INV-102): many tests fail sign-ins on purpose; SignInBrakeTests switches it on.
            b.UseSetting("SignInBrake:Enabled", "false");
            // Likewise the unused-session sweep: tests seed sessions the sweep would count as unused, and drive it by hand.
            b.UseSetting("Sessions:UnusedSweepEnabled", "false");
            // And the deleted-user sweep (ADR-0030): tests seed ghost rows on purpose and run one pass by hand.
            b.UseSetting("DeletedUserSweep:Enabled", "false");
            b.ConfigureServices(s => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, LoopbackRemoteIpStartupFilter>(s));
        });

        // Force startup (and therefore migrations) once.
        using var client = Factory.CreateClient();
        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        response.EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
        if (Directory.Exists(AttachmentRoot))
        {
            Directory.Delete(AttachmentRoot, recursive: true);
        }
    }

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async Task<T?> ScalarAsync<T>(string sql, params object[] args)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    public async Task ExecuteAsync(string sql, params object[] args)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Seeds a user and an active session directly (Phase 1 has no login endpoint yet). Returns the raw cookie token.</summary>
    public async Task<(Guid UserId, Guid SessionId, string Token)> CreateUserWithSessionAsync()
    {
        var userId = Guid.CreateVersion7();
        var sessionId = Guid.CreateVersion7();
        // Take the random tail: the head of a v7 GUID is a millisecond timestamp and collides under parallel tests.
        var name = "u" + userId.ToString("N")[^12..];
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        await ExecuteAsync(
            "INSERT INTO identity.users (id, email, normalized_email, username, normalized_username, password_hash, created_at) " +
            "VALUES ($1, $2, upper($2), $3, upper($3), 'not-a-real-hash', now())",
            userId, $"{name}@example.test", name);
        await ExecuteAsync(
            "INSERT INTO identity.sessions (id, user_id, token_hash, is_persistent, created_at, last_seen_at, expires_at) " +
            "VALUES ($1, $2, $3, true, now(), now(), now() + interval '30 days')",
            sessionId, userId, SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        return (userId, sessionId, token);
    }
}
