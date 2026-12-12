using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// A send or an edit checks access when it starts, then does slow work (claiming files, waiting for the conversation's send
/// lock, reading attachments) before it writes. A ban, an unfriend or a room removal that commits in that time must stop the
/// write: access is checked again right before it (INV-41, INV-68). The hook below commits the loss of access deterministically
/// inside that window.
/// </summary>
public sealed class LateAccessLossTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV41_a_ban_that_commits_while_a_dm_send_claims_its_files_stops_the_send()
    {
        var hook = new AccessLossHook();
        using var host = HostWith(hook);
        var world = new World(fx, host);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);
        var file = await UploadAsync(alice, dm.Id);

        hook.DuringClaim = () => world.BanUserAsync(bob, alice); // bob bans alice after her send passed its first check
        using var response = await world.SendRawAsync(alice, dm.Id, "after the ban", attachmentIds: [file.Id]);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); // the DM is frozen: read-only, not hidden
        Assert.Equal(0L, await MessageCountAsync(dm.Id));
        Assert.Null(await ClaimTokenAsync(file.Id)); // the drafts go free at once, not after the claim expires
    }

    [Fact]
    public async Task INV68_a_removal_that_commits_while_a_room_send_claims_its_files_stops_the_send()
    {
        var hook = new AccessLossHook();
        using var host = HostWith(hook);
        var world = new World(fx, host);
        var owner = await world.UserAsync();
        var member = await world.UserAsync();
        var roomId = await world.CreateRoomAsync(owner);
        await world.AddRoomMemberAsync(roomId, member);
        var conversation = await world.RoomConversationAsync(member, roomId);
        var file = await UploadAsync(member, conversation.Id);

        hook.DuringClaim = () => RemoveAndBanAsync(world, roomId, member, owner);
        using var response = await world.SendRawAsync(member, conversation.Id, "after the ban", attachmentIds: [file.Id]);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); // lost access never leaks the room (INV-52)
        Assert.Equal(0L, await MessageCountAsync(conversation.Id));
        Assert.Null(await ClaimTokenAsync(file.Id));
    }

    [Fact]
    public async Task INV41_a_send_cancelled_during_the_access_recheck_frees_its_claim()
    {
        var hook = new AccessLossHook();
        using var host = HostWith(hook);
        var world = new World(fx, host);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);
        var file = await UploadAsync(alice, dm.Id);

        // The tab goes away after the claim, so the re-check runs on a cancelled request.
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        hook.DuringClaim = async () => await abort.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => alice.Http.PostAsJsonAsync(
            $"/api/messaging/conversations/{dm.Id}/messages", new { text = "never sent", attachmentIds = new[] { file.Id } }, abort.Token));

        // The server finishes on its own after the client left: the drafts go free at once, not after the claim expires.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (await ClaimTokenAsync(file.Id) is not null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25, Ct);
        }

        Assert.Null(await ClaimTokenAsync(file.Id));
        Assert.Equal(0L, await MessageCountAsync(dm.Id));
    }

    [Fact]
    public async Task INV41_a_ban_that_commits_while_an_edit_is_prepared_stops_the_edit()
    {
        var hook = new AccessLossHook();
        using var host = HostWith(hook);
        var world = new World(fx, host);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);
        var sent = await world.SendAsync(alice, dm.Id, "original");

        hook.DuringAttachmentLookup = () => world.BanUserAsync(bob, alice);
        using var response = await alice.Http.PatchAsJsonAsync(
            $"/api/messaging/conversations/{dm.Id}/messages/{sent.Id}", new { text = "edited after the ban" }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("original", await fx.ScalarAsync<string>("SELECT text FROM messaging.messages WHERE id = $1", sent.Id));
    }

    [Fact]
    public async Task INV68_a_removal_that_commits_while_an_edit_is_prepared_stops_the_edit()
    {
        var hook = new AccessLossHook();
        using var host = HostWith(hook);
        var world = new World(fx, host);
        var owner = await world.UserAsync();
        var member = await world.UserAsync();
        var roomId = await world.CreateRoomAsync(owner);
        await world.AddRoomMemberAsync(roomId, member);
        var conversation = await world.RoomConversationAsync(member, roomId);
        var sent = await world.SendAsync(member, conversation.Id, "original");

        hook.DuringAttachmentLookup = () => RemoveAndBanAsync(world, roomId, member, owner);
        using var response = await member.Http.PatchAsJsonAsync(
            $"/api/messaging/conversations/{conversation.Id}/messages/{sent.Id}", new { text = "edited after the ban" }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("original", await fx.ScalarAsync<string>("SELECT text FROM messaging.messages WHERE id = $1", sent.Id));
    }

    [Fact]
    public async Task INV42_an_unfriend_that_commits_while_an_edit_is_prepared_stops_the_edit()
    {
        var hook = new AccessLossHook();
        using var host = HostWith(hook);
        var world = new World(fx, host);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);
        var sent = await world.SendAsync(alice, dm.Id, "original");

        hook.DuringAttachmentLookup = () => world.UnfriendAsync(alice, bob); // the edit reads the message's files before it saves
        using var response = await alice.Http.PatchAsJsonAsync(
            $"/api/messaging/conversations/{dm.Id}/messages/{sent.Id}", new { text = "edited after the unfriend" }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("original", await fx.ScalarAsync<string>("SELECT text FROM messaging.messages WHERE id = $1", sent.Id));
    }

    // --- helpers --------------------------------------------------------------------------------

    private WebApplicationFactory<Program> HostWith(AccessLossHook hook)
        => fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            var catalog = s.Single(d => d.ServiceType == typeof(IAttachmentCatalog));
            s.Remove(catalog);
            s.AddScoped<IAttachmentCatalog>(sp => new HookedCatalog(
                (IAttachmentCatalog)ActivatorUtilities.CreateInstance(sp, catalog.ImplementationType!), hook));
        }));

    /// <summary>"Remove member" is a ban (INV-65): the membership goes and a ban row takes its place.</summary>
    private async Task RemoveAndBanAsync(World world, Guid roomId, TestUser member, TestUser owner)
    {
        await world.RemoveRoomMemberAsync(roomId, member);
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", roomId, member.Id, owner.Id);
    }

    private Task<long> MessageCountAsync(Guid conversationId)
        => fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", conversationId);

    private Task<Guid?> ClaimTokenAsync(Guid attachmentId)
        => fx.ScalarAsync<Guid?>("SELECT claim_token FROM attachments.attachments WHERE id = $1", attachmentId);

    private static async Task<AttachmentView> UploadAsync(TestUser user, Guid conversationId)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-claim");
        form.Add(content, "file", "draft.bin");
        using var response = await user.Http.PostAsync(new Uri($"/api/attachments/conversations/{conversationId}", UriKind.Relative), form, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<AttachmentView>(Ct))!;
    }

    /// <summary>One-shot actions run inside the window between a write's first access check and its write.</summary>
    private sealed class AccessLossHook
    {
        public Func<Task>? DuringClaim { get; set; }

        public Func<Task>? DuringAttachmentLookup { get; set; }

        public static async Task RunOnceAsync(Func<Task>? action)
        {
            if (action is not null)
            {
                await action();
            }
        }
    }

    private sealed class HookedCatalog(IAttachmentCatalog inner, AccessLossHook hook) : IAttachmentCatalog
    {
        public async Task<IReadOnlyList<AttachmentInfo>> ClaimAsync(
            ConversationId conversationId, UserId uploaderId, IReadOnlyCollection<AttachmentId> ids, Guid claimToken, CancellationToken cancellationToken)
        {
            var claimed = await inner.ClaimAsync(conversationId, uploaderId, ids, claimToken, cancellationToken);
            var action = hook.DuringClaim;
            hook.DuringClaim = null;
            await AccessLossHook.RunOnceAsync(action);
            return claimed;
        }

        public Task ReleaseAsync(Guid claimToken, CancellationToken cancellationToken) => inner.ReleaseAsync(claimToken, cancellationToken);

        public async Task<IReadOnlyList<AttachmentInfo>> GetForMessagesAsync(
            ConversationId conversationId, IReadOnlyCollection<MessageId> messageIds, CancellationToken cancellationToken)
        {
            var action = hook.DuringAttachmentLookup;
            hook.DuringAttachmentLookup = null;
            await AccessLossHook.RunOnceAsync(action);
            return await inner.GetForMessagesAsync(conversationId, messageIds, cancellationToken);
        }
    }
}
