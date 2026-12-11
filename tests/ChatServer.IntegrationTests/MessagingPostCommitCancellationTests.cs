using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// A client that disconnects right after the message, edit or delete was committed must not leave it half-done:
/// attachments stay bound (or the message is removed), and the conversation still gets its push (INV-83, INV-03).
/// The disconnect is injected at the first post-commit step, so the request token is already cancelled there.
/// </summary>
public sealed class MessagingPostCommitCancellationTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV83_send_cancelled_after_commit_still_binds_attachments()
    {
        using var cts = new CancellationTokenSource();
        // The binding is a durable event delivered after the commit (ADR-0024); the first step the client can still cancel is the push.
        using var factory = CancelAt(cts, publishing: null, pushing: "MessagePosted");
        var (alice, _, dm) = await FriendsWithDmAsync(factory);
        var file = await UploadAsync(alice, dm.Id, [1, 2, 3]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(alice, dm.Id, null, [file.Id], cts.Token));

        // The request was abandoned, but the handler must still finish the binding: wait for it, never an empty message.
        await Eventually(async () => await fx.ScalarAsync<long?>("SELECT message_id FROM attachments.attachments WHERE id = $1", file.Id) is not null);
        var messageId = await fx.ScalarAsync<long>("SELECT id FROM messaging.messages WHERE conversation_id = $1", dm.Id);
        Assert.Equal(messageId, await fx.ScalarAsync<long?>("SELECT message_id FROM attachments.attachments WHERE id = $1", file.Id));
    }

    [Fact]
    public async Task INV03_send_cancelled_after_commit_still_pushes()
    {
        using var cts = new CancellationTokenSource();
        using var factory = CancelAt(cts, publishing: null, pushing: "MessagePosted");
        var (alice, bob, dm) = await FriendsWithDmAsync(factory);
        await using var connection = new World(fx, factory).Connect(bob);
        var posted = Subscribe.To(connection, "MessagePosted");
        var notified = Subscribe.To(connection, "MessageNotification");
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("JoinConversation", dm.Id, Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(alice, dm.Id, "still delivered", [], cts.Token));

        Assert.Equal("still delivered", (await World.NextAsync(posted, Limits.MessageDeliveryBudget)).GetProperty("text").GetString());
        await World.NextAsync(notified, Limits.MessageDeliveryBudget);
    }

    [Fact]
    public async Task INV03_edit_cancelled_after_commit_still_pushes()
    {
        using var cts = new CancellationTokenSource();
        using var factory = CancelAt(cts, publishing: null, pushing: "MessageEdited");
        var (alice, bob, dm) = await FriendsWithDmAsync(factory);
        var sent = await SendOkAsync(alice, dm.Id, "v1");
        await using var connection = new World(fx, factory).Connect(bob);
        var edited = Subscribe.To(connection, "MessageEdited");
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("JoinConversation", dm.Id, Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => alice.Http.PatchAsJsonAsync(new Uri($"/api/messaging/conversations/{dm.Id}/messages/{sent.Id}", UriKind.Relative), new { text = "v2" }, cts.Token));

        Assert.Equal("v2", (await World.NextAsync(edited, Limits.MessageDeliveryBudget)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task INV03_delete_cancelled_after_commit_still_publishes_and_pushes()
    {
        using var cts = new CancellationTokenSource();
        using var factory = CancelAt(cts, publishing: typeof(MessageDeleted), pushing: null);
        var (alice, bob, dm) = await FriendsWithDmAsync(factory);
        var sent = await SendOkAsync(alice, dm.Id, "to delete");
        await using var connection = new World(fx, factory).Connect(bob);
        var deleted = Subscribe.To(connection, "MessageDeleted");
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("JoinConversation", dm.Id, Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => alice.Http.DeleteAsync(new Uri($"/api/messaging/conversations/{dm.Id}/messages/{sent.Id}", UriKind.Relative), cts.Token));

        Assert.Equal(sent.Id, (await World.NextAsync(deleted, Limits.MessageDeliveryBudget)).GetProperty("messageId").GetInt64());
    }

    [Fact]
    public async Task INV83_mark_read_cancelled_after_commit_still_pushes_ReadMarkerMoved()
    {
        using var cts = new CancellationTokenSource();
        using var factory = CancelAt(cts, publishing: null, pushing: "ReadMarkerMoved");
        var (alice, bob, dm) = await FriendsWithDmAsync(factory);
        var sent = await SendOkAsync(alice, dm.Id, "read me");
        await using var connection = new World(fx, factory).Connect(bob);
        var moved = Subscribe.To(connection, "ReadMarkerMoved");
        await connection.StartAsync(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => bob.Http.PutAsJsonAsync(new Uri($"/api/messaging/conversations/{dm.Id}/read", UriKind.Relative), new { lastReadMessageId = sent.Id }, cts.Token));

        Assert.Equal(sent.Id, (await World.NextAsync(moved, Limits.MessageDeliveryBudget)).GetProperty("lastReadMessageId").GetInt64());
    }

    [Fact]
    public async Task INV68_removing_a_member_cancelled_after_commit_still_pushes_RoomAccessChanged()
    {
        using var cts = new CancellationTokenSource();
        using var factory = CancelAt(cts, publishing: null, pushing: "RoomAccessChanged");
        var world = new World(fx, factory);
        var owner = await world.UserAsync();
        var kicked = await world.UserAsync();
        var roomId = await world.CreateRoomAsync(owner);
        await world.AddRoomMemberAsync(roomId, kicked);
        await using var connection = world.Connect(kicked);
        var pushed = Subscribe.To(connection, "RoomAccessChanged");
        await connection.StartAsync(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{kicked.Id}", UriKind.Relative), cts.Token));

        Assert.Equal(roomId, (await World.NextAsync(pushed, Limits.MessageDeliveryBudget)).GetProperty("roomId").GetGuid());
    }

    [Fact]
    public async Task INV41_sending_a_friend_request_cancelled_after_commit_still_pushes_FriendRequestsChanged()
    {
        using var cts = new CancellationTokenSource();
        using var factory = CancelAt(cts, publishing: null, pushing: "FriendRequestsChanged");
        var world = new World(fx, factory);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await using var connection = world.Connect(bob);
        var pushed = Subscribe.To(connection, "FriendRequestsChanged");
        await connection.StartAsync(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => alice.Http.PostAsJsonAsync(new Uri("/api/social/friend-requests", UriKind.Relative), new { userId = bob.Id }, cts.Token));

        await World.NextAsync(pushed, Limits.MessageDeliveryBudget);
    }

    // --- helpers --------------------------------------------------------------------------------

    private WebApplicationFactory<Program> CancelAt(CancellationTokenSource cts, Type? publishing, string? pushing)
        => fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddHttpContextAccessor();
            var publisher = s.Single(d => d.ServiceType == typeof(IIntegrationEventPublisher));
            s.Remove(publisher);
            s.AddScoped<IIntegrationEventPublisher>(sp => new CancellingPublisher(
                (IIntegrationEventPublisher)ActivatorUtilities.CreateInstance(sp, publisher.ImplementationType!), cts, publishing,
                sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()));
            var notifier = s.Single(d => d.ServiceType == typeof(IRealtimeNotifier));
            s.Remove(notifier);
            s.AddSingleton<IRealtimeNotifier>(sp => new CancellingNotifier(
                (IRealtimeNotifier)ActivatorUtilities.CreateInstance(sp, notifier.ImplementationType!), cts, pushing,
                sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()));
        }));

    private async Task<(TestUser Alice, TestUser Bob, ConversationView Dm)> FriendsWithDmAsync(WebApplicationFactory<Program> factory)
    {
        var world = new World(fx, factory);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        return (alice, bob, await world.DirectAsync(alice, bob));
    }

    private static Task<HttpResponseMessage> SendAsync(TestUser user, Guid conversationId, string? text, Guid[] attachmentIds, CancellationToken ct)
        => user.Http.PostAsJsonAsync($"/api/messaging/conversations/{conversationId}/messages", new { text, attachmentIds }, ct);

    private static async Task<MessageView> SendOkAsync(TestUser user, Guid conversationId, string text)
    {
        using var response = await SendAsync(user, conversationId, text, [], Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<MessageView>(Ct))!;
    }

    private static async Task<AttachmentView> UploadAsync(TestUser user, Guid conversationId, byte[] content)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/x-lie");
        form.Add(file, "file", "draft.bin");
        using var response = await user.Http.PostAsync(new Uri($"/api/attachments/conversations/{conversationId}", UriKind.Relative), form, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AttachmentView>(Ct))!;
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < until, "Condition not met within 5 s.");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>Cancels the client and waits until the server's own request token reports the abort, so the test cannot pass without the abort having happened.</summary>
    private static async Task DisconnectAsync(CancellationTokenSource cts, Microsoft.AspNetCore.Http.IHttpContextAccessor http)
    {
        await cts.CancelAsync();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (http.HttpContext?.RequestAborted.IsCancellationRequested != true)
        {
            Assert.True(DateTime.UtcNow < until, "The client abort never reached the server.");
            await Task.Delay(10, CancellationToken.None);
        }
    }

    /// <summary>Simulates the disconnect: cancels the request, waits for the abort to reach the server, then runs the real publisher with the token it was given.</summary>
    private sealed class CancellingPublisher(IIntegrationEventPublisher inner, CancellationTokenSource cts, Type? on, Microsoft.AspNetCore.Http.IHttpContextAccessor http) : IIntegrationEventPublisher
    {
        public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IEphemeralIntegrationEvent
        {
            if (typeof(TEvent) == on)
            {
                await DisconnectAsync(cts, http);
            }

            await inner.PublishAsync(integrationEvent, cancellationToken);
        }
    }

    private sealed class CancellingNotifier(IRealtimeNotifier inner, CancellationTokenSource cts, string? on, Microsoft.AspNetCore.Http.IHttpContextAccessor http) : IRealtimeNotifier
    {
        public async Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken)
        {
            if (eventName == on)
            {
                await DisconnectAsync(cts, http);
            }

            await inner.ToUserAsync(userId, eventName, payload, cancellationToken);
        }

        public async Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
        {
            if (eventName == on)
            {
                await DisconnectAsync(cts, http);
            }

            await inner.ToUsersAsync(userIds, eventName, payload, cancellationToken);
        }

        public async Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken)
        {
            if (eventName == on)
            {
                await DisconnectAsync(cts, http);
            }

            await inner.ToConversationAsync(conversationId, eventName, payload, cancellationToken);
        }

        public Task ToUsersNotInConversationAsync(ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
            => inner.ToUsersNotInConversationAsync(conversationId, userIds, eventName, payload, cancellationToken);

        public Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, DateTimeOffset? membershipVersion, CancellationToken cancellationToken)
            => inner.RemoveUserFromConversationAsync(conversationId, userId, membershipVersion, cancellationToken);

        public Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken)
            => inner.CloseConversationAsync(conversationId, cancellationToken);
    }
}
