using System.Net;
using System.Net.Http.Json;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// Account deletion across modules when a downstream handler fails (INV-25, INV-70, INV-54).
/// Phase 1 cleanup is best-effort (ADR-0006): the account is gone, and RoomDeleted must still start the purge.
/// </summary>
public sealed class IdentityDeletionResilienceTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV25_deletion_succeeds_and_clears_cookie_even_if_a_downstream_handler_fails()
    {
        var (userId, token) = await RegisterAndSignInAsync();
        var foreignRoom = await SeedRoomAsync(owner: Guid.CreateVersion7());
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", foreignRoom, userId);

        using var factory = WithFailing<RoomMemberRemoved>();
        using var response = await DeleteAccountAsync(factory, token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("chat_session=;", StringComparison.Ordinal));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE id = $1", userId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE user_id = $1", userId));
    }

    [Fact]
    public async Task INV25_INV70_INV54_owned_room_purge_reaches_attachments_even_if_member_notifications_fail()
    {
        var (userId, token) = await RegisterAndSignInAsync();
        var room = await SeedRoomAsync(owner: userId);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", room, Guid.CreateVersion7());
        var conversation = Guid.CreateVersion7();
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", conversation, room);
        await fx.ExecuteAsync("INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'bye', now())", conversation, userId);

        var key = $"2026/12/{Guid.NewGuid():N}";
        var file = Path.Combine(fx.AttachmentRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3], Ct);
        await fx.ExecuteAsync(
            "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
            "VALUES ($1, $2, $3, 'doc.pdf', 'application/pdf', 3, 2, $4, now())",
            Guid.CreateVersion7(), conversation, userId, key);

        using var factory = WithFailing<RoomMemberRemoved>();
        using var response = await DeleteAccountAsync(factory, token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", room));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", conversation));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", conversation));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task INV25_user_deleted_handlers_are_idempotent()
    {
        var user = Guid.CreateVersion7();
        var owned = await SeedRoomAsync(owner: user);
        var foreign = await SeedRoomAsync(owner: Guid.CreateVersion7());
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", foreign, user);
        var friend = Guid.CreateVersion7();
        var (low, high) = user.CompareTo(friend) < 0 ? (user, friend) : (friend, user);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);

        for (var i = 0; i < 2; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var events = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
            await events.PublishAsync(new UserDeleted(new UserId(user)), Ct);
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", owned));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", foreign));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE user_id = $1", user));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM social.friendships WHERE user_low_id = $1 OR user_high_id = $1", user));
    }

    private WebApplicationFactory<Program> WithFailing<TEvent>()
        where TEvent : IIntegrationEvent
        => fx.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddScoped<IIntegrationEventHandler<TEvent>, FailingHandler<TEvent>>()));

    private static async Task<HttpResponseMessage> DeleteAccountAsync(WebApplicationFactory<Program> factory, string token)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri("/api/identity/account", UriKind.Relative))
        {
            Content = JsonContent.Create(new { password = Password }),
        };
        request.Headers.Add("Cookie", $"chat_session={token}");
        return await client.SendAsync(request, Ct);
    }

    private async Task<(Guid UserId, string Token)> RegisterAndSignInAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var email = $"del-{id}@example.test";
        using var client = fx.Factory.CreateClient();
        using var register = await client.PostAsJsonAsync("/api/identity/register", new { email, username = "del" + id, password = Password }, Ct);
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        using var signIn = await client.PostAsJsonAsync("/api/identity/sign-in", new { email, password = Password, keepSignedIn = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var cookie = signIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
        var userId = await fx.ScalarAsync<Guid>("SELECT id FROM identity.users WHERE normalized_email = upper($1)", email);
        return (userId, cookie.Split(';')[0]["chat_session=".Length..]);
    }

    private async Task<Guid> SeedRoomAsync(Guid owner)
    {
        var id = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            id, "room-" + id.ToString("N"), owner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", id, owner);
        return id;
    }

    private sealed class FailingHandler<TEvent> : IIntegrationEventHandler<TEvent>
        where TEvent : IIntegrationEvent
    {
        public Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
            => throw new InvalidOperationException("simulated downstream failure");
    }
}
