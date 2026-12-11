using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>Records every integration event published through the in-process publisher.</summary>
public sealed class EventLog
{
    private readonly ConcurrentQueue<IIntegrationEvent> _events = new();

    public void Add(IIntegrationEvent e) => _events.Enqueue(e);

    public IReadOnlyList<IIntegrationEvent> All() => _events.ToList();

    public IReadOnlyList<T> Of<T>() where T : IIntegrationEvent => _events.OfType<T>().ToList();
}

internal sealed class RecordingHandler<TEvent>(EventLog log) : IIntegrationEventHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    public Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
    {
        log.Add(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>A seeded user plus an HTTP client that carries their session cookie.</summary>
public sealed class SeededUser : IDisposable
{
    public required UserId Id { get; init; }

    public required string Username { get; init; }

    public required HttpClient Client { get; init; }

    public void Dispose() => Client.Dispose();
}

/// <summary>Shared helpers for the Social and Rooms slice tests.</summary>
public sealed class SocialRoomsHost
{
    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _factory;
    private static EventLog? _log;

    public SocialRoomsHost(ChatServerFixture fx)
    {
        Fixture = fx;
        lock (Gate)
        {
            if (_factory is null)
            {
                var log = new EventLog();
                _log = log;
                _factory = fx.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
                {
                    s.AddSingleton(log);
                    s.AddScoped(typeof(IIntegrationEventHandler<>), typeof(RecordingHandler<>));
                }));
            }
        }
    }

    public ChatServerFixture Fixture { get; }

    public static WebApplicationFactory<Program> Factory => _factory!;

    public static EventLog Events => _log!;

    public async Task<SeededUser> NewUserAsync()
    {
        var (id, _, token) = await Fixture.CreateUserWithSessionAsync();
        var username = (await Fixture.ScalarAsync<string>("SELECT username FROM identity.users WHERE id = $1", id))!;
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"chat_session={token}");
        client.DefaultRequestHeaders.Add("X-Requested-With", "chat-web");
        return new SeededUser { Id = new UserId(id), Username = username, Client = client };
    }

    public static async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    public static Task<DirectChatState> DirectStateAsync(UserId a, UserId b)
        => WithScopeAsync(sp => sp.GetRequiredService<IDirectChatPolicy>().GetStateAsync(a, b, TestContext.Current.CancellationToken));

    public static Task<ConversationAccess> AccessAsync(Guid conversationId, UserId user)
        => WithScopeAsync(sp => sp.GetRequiredService<IConversationAccessQuery>()
            .GetAccessAsync(new ConversationId(conversationId), user, TestContext.Current.CancellationToken));

    public async Task<Guid> CreateDirectConversationAsync(UserId a, UserId b)
    {
        var (low, high) = a.Value.CompareTo(b.Value) < 0 ? (a.Value, b.Value) : (b.Value, a.Value);
        var id = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, direct_user_low_id, direct_user_high_id, created_at) VALUES ($1, 2, $2, $3, now())",
            id, low, high);
        return id;
    }

    public async Task<Guid> CreateRoomConversationAsync(Guid roomId)
    {
        var id = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", id, roomId);
        return id;
    }

    public static string UniqueName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(40, prefix.Length + 9)];

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken));

    public static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
        => (await JsonAsync(response)).TryGetProperty("code", out var code) ? code.GetString() : null;

    public static async Task<HttpResponseMessage> PostAsync(HttpClient c, string url, object? body = null)
        => await c.PostAsJsonAsync(new Uri(url, UriKind.Relative), body ?? new { }, TestContext.Current.CancellationToken);

    public static async Task<HttpResponseMessage> GetAsync(HttpClient c, string url)
        => await c.GetAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);

    public static async Task<HttpResponseMessage> DeleteAsync(HttpClient c, string url)
        => await c.DeleteAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);

    public static async Task<HttpResponseMessage> PutAsync(HttpClient c, string url)
        => await c.PutAsync(new Uri(url, UriKind.Relative), content: null, TestContext.Current.CancellationToken);

    public static void AssertStatus(HttpStatusCode expected, HttpResponseMessage response)
        => Assert.Equal(expected, response.StatusCode);
}
