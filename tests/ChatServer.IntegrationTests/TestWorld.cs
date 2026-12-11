#pragma warning disable CA1822 // Helpers stay instance methods so tests read uniformly.
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;

namespace ChatServer.IntegrationTests;

internal sealed record ConversationView(Guid Id, string Kind, Guid? RoomId, Guid? OtherUserId, string Access);

internal sealed record ReplyView(long Id, Guid AuthorId, string? Text);

internal sealed record AttachmentView(Guid Id, string FileName, string ContentType, long SizeBytes, bool IsImage, string? Comment);

internal sealed record MessageView(
    long Id, Guid ConversationId, Guid AuthorId, string? Text, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt,
    ReplyView? ReplyTo, List<AttachmentView> Attachments);

internal sealed record HistoryView(List<MessageView> Messages, long? NextBefore);

internal sealed record UnreadItem(Guid ConversationId, int Count, string Kind, Guid? RoomId, Guid? OtherUserId);

internal sealed record UnreadView(List<UnreadItem> Conversations);

internal sealed record PresenceItem(Guid UserId, string Status);

internal sealed record PresenceView(List<PresenceItem> Users);

internal sealed class TestUser(Guid id, string token, HttpClient http)
{
    public Guid Id { get; } = id;

    public string Token { get; } = token;

    public HttpClient Http { get; } = http;
}

/// <summary>Seeds users, friendships, bans and room memberships directly in SQL (the Social and Rooms write endpoints are not part of this slice).</summary>
internal sealed class World(ChatServerFixture fx, WebApplicationFactory<Program>? factory = null)
{
    public WebApplicationFactory<Program> Factory { get; } = factory ?? fx.Factory;

    public async Task<TestUser> UserAsync()
    {
        var (id, _, token) = await fx.CreateUserWithSessionAsync();
        var http = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        http.DefaultRequestHeaders.Add("Cookie", $"chat_session={token}");
        http.DefaultRequestHeaders.Add("X-Requested-With", "chat-web");
        return new TestUser(id, token, http);
    }

    public Task BefriendAsync(TestUser a, TestUser b)
    {
        var (low, high) = Order(a.Id, b.Id);
        return fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);
    }

    public Task UnfriendAsync(TestUser a, TestUser b)
    {
        var (low, high) = Order(a.Id, b.Id);
        return fx.ExecuteAsync("DELETE FROM social.friendships WHERE user_low_id = $1 AND user_high_id = $2", low, high);
    }

    /// <summary>A user-to-user ban also ends the friendship (INV-41).</summary>
    public async Task BanUserAsync(TestUser banner, TestUser banned)
    {
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, now())", banner.Id, banned.Id);
        await UnfriendAsync(banner, banned);
    }

    public async Task<Guid> CreateRoomAsync(TestUser owner)
    {
        var id = Guid.CreateVersion7();
        var name = "room-" + id.ToString("N");
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            id, name, owner.Id);
        await AddRoomMemberAsync(id, owner, 3);
        return id;
    }

    /// <summary>Role: 1 member, 2 admin, 3 owner.</summary>
    public Task AddRoomMemberAsync(Guid roomId, TestUser user, short role = 1)
        => fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, $3, now())", roomId, user.Id, role);

    public Task RemoveRoomMemberAsync(Guid roomId, TestUser user)
        => fx.ExecuteAsync("DELETE FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, user.Id);

    public async Task<ConversationView> DirectAsync(TestUser me, TestUser other)
    {
        using var response = await me.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = other.Id }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationView>(TestContext.Current.CancellationToken))!;
    }

    public async Task<ConversationView> RoomConversationAsync(TestUser me, Guid roomId)
    {
        using var response = await me.Http.PutAsync(new Uri($"/api/messaging/rooms/{roomId}/conversation", UriKind.Relative), null, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationView>(TestContext.Current.CancellationToken))!;
    }

    public async Task<HttpResponseMessage> SendRawAsync(
        TestUser me, Guid conversationId, string? text, long? replyToId = null, IReadOnlyCollection<Guid>? attachmentIds = null)
        => await me.Http.PostAsJsonAsync(
            $"/api/messaging/conversations/{conversationId}/messages",
            new { text, replyToId, attachmentIds = attachmentIds ?? [] },
            TestContext.Current.CancellationToken);

    public async Task<MessageView> SendAsync(
        TestUser me, Guid conversationId, string? text, long? replyToId = null, IReadOnlyCollection<Guid>? attachmentIds = null)
    {
        using var response = await SendRawAsync(me, conversationId, text, replyToId, attachmentIds);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (await response.Content.ReadFromJsonAsync<MessageView>(TestContext.Current.CancellationToken))!;
    }

    public async Task<HttpResponseMessage> HistoryRawAsync(TestUser me, Guid conversationId, long? before = null, int? limit = null)
    {
        var query = new List<string>();
        if (before is { } b)
        {
            query.Add($"before={b}");
        }

        if (limit is { } l)
        {
            query.Add($"limit={l}");
        }

        var suffix = query.Count == 0 ? string.Empty : "?" + string.Join('&', query);
        return await me.Http.GetAsync(new Uri($"/api/messaging/conversations/{conversationId}/messages{suffix}", UriKind.Relative), TestContext.Current.CancellationToken);
    }

    public async Task<HistoryView> HistoryAsync(TestUser me, Guid conversationId, long? before = null, int? limit = null)
    {
        using var response = await HistoryRawAsync(me, conversationId, before, limit);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<HistoryView>(TestContext.Current.CancellationToken))!;
    }

    public HubConnection Connect(TestUser user)
    {
        var server = Factory.Server;
        return new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/chat"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.Headers["Cookie"] = $"chat_session={user.Token}";
            })
            .Build();
    }

    public static async Task<T> NextAsync<T>(Task<T> pending, TimeSpan timeout)
    {
        var finished = await Task.WhenAny(pending, Task.Delay(timeout, TestContext.Current.CancellationToken));
        Assert.True(finished == pending, $"Nothing received within {timeout.TotalSeconds:0.#} s.");
        return await pending;
    }

    public static async Task<bool> ReceivesNothingAsync<T>(Task<T> pending, TimeSpan window)
        => await Task.WhenAny(pending, Task.Delay(window, TestContext.Current.CancellationToken)) != pending;

    private static (Guid Low, Guid High) Order(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
}

internal static class Subscribe
{
    /// <summary>Completes with the first payload of <paramref name="eventName"/> accepted by <paramref name="match"/>.</summary>
    public static Task<JsonElement> To(HubConnection connection, string eventName, Func<JsonElement, bool>? match = null)
    {
        var source = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<JsonElement>(eventName, payload =>
        {
            if (match is null || match(payload))
            {
                source.TrySetResult(payload);
            }
        });
        return source.Task;
    }
}
