using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// ADR-0024: sending a message with attachments is claim, commit, bind. A crash at any point leaves either a claim that
/// expires (no message) or a committed message whose binding the outbox finishes. Never a committed message with a
/// file that is silently unbound.
/// </summary>
public sealed class AttachmentClaimBindingTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV83_INV97_a_crash_between_the_message_commit_and_the_binding_is_completed_after_recovery()
    {
        using var crashed = fx.Isolated(new ManualClock(), inline: false); // inline off = the process died right after the commit
        var world = new World(fx, crashed);
        var (alice, bob, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);

        var sent = await world.SendAsync(alice, dm.Id, "with a file", attachmentIds: [file.Id]);

        // The message is committed, the file is claimed but not bound yet, and the event waits in the outbox.
        Assert.Null(await BoundMessageAsync(file.Id));
        Assert.NotNull(await ClaimTokenAsync(file.Id));
        Assert.Equal(1L, await PendingBindingsAsync(file.Id));
        using (var early = await bob.Http.GetAsync(new Uri($"/api/attachments/{file.Id}", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, early.StatusCode); // still a private draft: nothing leaks before the binding
        }

        using var restarted = fx.Isolated(new ManualClock(), inline: false);
        await restarted.Services.DrainAsync();

        Assert.Equal(sent.Id, await BoundMessageAsync(file.Id));
        Assert.Null(await ClaimTokenAsync(file.Id));
        Assert.Equal(0L, await PendingBindingsAsync(file.Id));
        var history = await world.HistoryAsync(bob, dm.Id);
        Assert.Equal(file.Id, Assert.Single(Assert.Single(history.Messages).Attachments).Id);
        using var late = await bob.Http.GetAsync(new Uri($"/api/attachments/{file.Id}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
    }

    [Fact]
    public async Task INV83_a_claim_left_by_a_crash_before_the_commit_blocks_a_second_send_until_it_expires()
    {
        var clock = new ManualClock();
        using var host = fx.Isolated(clock, inline: true);
        var world = new World(fx, host);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);

        // The process died after the claim and before the message commit: no message, a claim nobody will finish.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IAttachmentCatalog>();
            Assert.Single(await catalog.ClaimAsync(new ConversationId(dm.Id), new UserId(alice.Id), [new AttachmentId(file.Id)], Guid.CreateVersion7(), Ct));
        }

        using (var blocked = await world.SendRawAsync(alice, dm.Id, null, attachmentIds: [file.Id]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", dm.Id));

        clock.Advance(TimeSpan.FromHours(1)); // the claim has expired: the draft is usable again
        var sent = await world.SendAsync(alice, dm.Id, null, attachmentIds: [file.Id]);

        Assert.Equal(sent.Id, await BoundMessageAsync(file.Id));
    }

    [Fact]
    public async Task INV83_two_claims_of_one_draft_never_both_win_and_a_retry_with_the_same_token_is_idempotent()
    {
        var (alice, dm, file) = await DraftAsync();
        var conversation = new ConversationId(dm.Id);
        var uploader = new UserId(alice.Id);
        var ids = new[] { new AttachmentId(file.Id) };
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var claims = await Task.WhenAll(ClaimAsync(conversation, uploader, ids, first), ClaimAsync(conversation, uploader, ids, second));

        Assert.Equal(1, claims.Count(c => c.Count == 1));
        var winner = claims[0].Count == 1 ? first : second;
        Assert.Single(await ClaimAsync(conversation, uploader, ids, winner)); // the same token again: still held, nothing changes
        Assert.Equal(winner, await ClaimTokenAsync(file.Id));
    }

    [Fact]
    public async Task INV83_a_send_with_an_attachment_that_does_not_qualify_releases_the_drafts_it_claimed()
    {
        var world = new World(fx);
        var (alice, bob, dm) = await FriendsWithDmAsync(world);
        var mine = await UploadAsync(alice, dm.Id);
        var theirs = await UploadAsync(bob, dm.Id);

        using (var rejected = await world.SendRawAsync(alice, dm.Id, null, attachmentIds: [mine.Id, theirs.Id]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        Assert.Null(await ClaimTokenAsync(mine.Id)); // released at once, not held until it expires
        var sent = await world.SendAsync(alice, dm.Id, null, attachmentIds: [mine.Id]);
        Assert.Equal(sent.Id, await BoundMessageAsync(mine.Id));
    }

    [Fact]
    public async Task INV83_concurrent_sends_of_one_draft_commit_exactly_one_message_and_the_losers_leave_none()
    {
        var world = new World(fx);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var response = await world.SendRawAsync(alice, dm.Id, null, attachmentIds: [file.Id]);
            return response.StatusCode;
        }));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.All(statuses.Where(s => s != HttpStatusCode.Created), s => Assert.Equal(HttpStatusCode.BadRequest, s));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", dm.Id));
        Assert.NotNull(await BoundMessageAsync(file.Id));
    }

    [Fact]
    public async Task INV97_a_replayed_MessageAttachmentsClaimed_binds_once()
    {
        using var host = fx.Isolated(new ManualClock(), inline: true);
        var world = new World(fx, host);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);
        var sent = await world.SendAsync(alice, dm.Id, null, attachmentIds: [file.Id]);
        Assert.Equal(sent.Id, await BoundMessageAsync(file.Id));
        var eventId = await fx.ScalarAsync<Guid>(
            "SELECT id FROM messaging.outbox_messages WHERE type = 'MessageAttachmentsClaimed' AND payload::text LIKE '%' || $1 || '%'", file.Id.ToString());
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.inbox_messages WHERE event_id = $1", eventId));

        // The dispatcher died after the handler ran but before it recorded the outcome, and the row was since un-bound
        // by something else: a replay that did not honour the inbox marker would bind it again.
        await fx.ExecuteAsync(
            "UPDATE attachments.attachments SET message_id = NULL, claim_token = (SELECT (payload->>'claimToken')::uuid FROM messaging.outbox_messages WHERE id = $2) WHERE id = $1",
            file.Id, eventId);
        await fx.ExecuteAsync(
            "UPDATE messaging.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            eventId, DateTimeOffset.UtcNow.AddMinutes(-1));
        await host.Services.DrainAsync();

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.inbox_messages WHERE event_id = $1", eventId));
        Assert.Null(await BoundMessageAsync(file.Id));
        Assert.True(await fx.ScalarAsync<bool>("SELECT processed_at IS NOT NULL FROM messaging.outbox_messages WHERE id = $1", eventId)); // delivered again, applied once
    }

    [Fact]
    public async Task INV97_the_binding_never_takes_a_file_claimed_by_another_send()
    {
        using var crashed = fx.Isolated(new ManualClock(), inline: false);
        var world = new World(fx, crashed);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);
        await world.SendAsync(alice, dm.Id, null, attachmentIds: [file.Id]);
        var stranger = Guid.CreateVersion7();
        await fx.ExecuteAsync("UPDATE attachments.attachments SET claim_token = $2 WHERE id = $1", file.Id, stranger); // another send took it over

        using var restarted = fx.Isolated(new ManualClock(), inline: false);
        await restarted.Services.DrainAsync();

        Assert.Null(await BoundMessageAsync(file.Id)); // the token no longer matches, so the stale event does not steal it
        Assert.Equal(stranger, await ClaimTokenAsync(file.Id));
    }

    [Fact]
    public async Task INV97_a_binding_delayed_past_the_claim_lifetime_still_binds_when_no_other_send_took_the_file()
    {
        var clock = new ManualClock();
        using var host = fx.Isolated(clock, inline: false);
        var world = new World(fx, host);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);
        var sent = await world.SendAsync(alice, dm.Id, null, attachmentIds: [file.Id]);

        clock.Advance(TimeSpan.FromHours(1)); // the outbox was stuck for far longer than the claim lives
        await host.Services.DrainAsync();

        Assert.Equal(sent.Id, await BoundMessageAsync(file.Id)); // bound by the token, not by the expiry
    }

    [Fact]
    public async Task INV54_INV97_a_binding_event_delivered_after_the_conversation_was_purged_completes_without_error()
    {
        using var crashed = fx.Isolated(new ManualClock(), inline: false);
        var world = new World(fx, crashed);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);
        await world.SendAsync(alice, dm.Id, null, attachmentIds: [file.Id]);
        await fx.ExecuteAsync("DELETE FROM attachments.attachments WHERE id = $1", file.Id); // what ConversationDeleted did meanwhile

        using var restarted = fx.Isolated(new ManualClock(), inline: false);
        await restarted.Services.DrainAsync();

        Assert.Equal(0L, await PendingBindingsAsync(file.Id)); // delivered once, not retried or parked
        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM messaging.outbox_messages WHERE type = 'MessageAttachmentsClaimed' AND dead_at IS NOT NULL AND payload::text LIKE '%' || $1 || '%'", file.Id.ToString()));
    }

    [Fact]
    public async Task INV83_a_send_that_fails_right_after_its_claim_frees_the_drafts_at_once()
    {
        using var faulty = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            var catalog = s.Single(d => d.ServiceType == typeof(IAttachmentCatalog));
            s.Remove(catalog);
            s.AddScoped<IAttachmentCatalog>(sp => new ClaimThenFail((IAttachmentCatalog)ActivatorUtilities.CreateInstance(sp, catalog.ImplementationType!)));
        }));
        var world = new World(fx, faulty);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        var file = await UploadAsync(alice, dm.Id);

        // The test server surfaces the unhandled fault to the caller instead of answering 500.
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.SendRawAsync(alice, dm.Id, null, attachmentIds: [file.Id]));

        Assert.Null(await ClaimTokenAsync(file.Id)); // not held for the claim lifetime
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", dm.Id));
    }

    // --- helpers --------------------------------------------------------------------------------

    private static async Task<(TestUser Alice, TestUser Bob, ConversationView Dm)> FriendsWithDmAsync(World world)
    {
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        return (alice, bob, await world.DirectAsync(alice, bob));
    }

    private async Task<(TestUser Alice, ConversationView Dm, AttachmentView File)> DraftAsync()
    {
        var world = new World(fx);
        var (alice, _, dm) = await FriendsWithDmAsync(world);
        return (alice, dm, await UploadAsync(alice, dm.Id));
    }

    private async Task<IReadOnlyList<AttachmentInfo>> ClaimAsync(ConversationId conversation, UserId uploader, AttachmentId[] ids, Guid token)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAttachmentCatalog>().ClaimAsync(conversation, uploader, ids, token, Ct);
    }

    private Task<long?> BoundMessageAsync(Guid attachmentId)
        => fx.ScalarAsync<long?>("SELECT message_id FROM attachments.attachments WHERE id = $1", attachmentId);

    private Task<Guid?> ClaimTokenAsync(Guid attachmentId)
        => fx.ScalarAsync<Guid?>("SELECT claim_token FROM attachments.attachments WHERE id = $1", attachmentId);

    private Task<long> PendingBindingsAsync(Guid attachmentId)
        => fx.ScalarAsync<long>(
            "SELECT count(*) FROM messaging.outbox_messages WHERE type = 'MessageAttachmentsClaimed' AND processed_at IS NULL AND dead_at IS NULL " +
            "AND payload::text LIKE '%' || $1 || '%'",
            attachmentId.ToString());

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

    /// <summary>Takes the claim, then fails as a disconnect or a database fault between the claim's UPDATE and its answer would.</summary>
    private sealed class ClaimThenFail(IAttachmentCatalog inner) : IAttachmentCatalog
    {
        public async Task<IReadOnlyList<AttachmentInfo>> ClaimAsync(
            ConversationId conversationId, UserId uploaderId, IReadOnlyCollection<AttachmentId> ids, Guid claimToken, CancellationToken cancellationToken)
        {
            await inner.ClaimAsync(conversationId, uploaderId, ids, claimToken, cancellationToken);
            throw new InvalidOperationException("injected fault after the claim");
        }

        public Task ReleaseAsync(Guid claimToken, CancellationToken cancellationToken) => inner.ReleaseAsync(claimToken, cancellationToken);

        public Task<IReadOnlyList<AttachmentInfo>> GetForMessagesAsync(
            ConversationId conversationId, IReadOnlyCollection<MessageId> messageIds, CancellationToken cancellationToken)
            => inner.GetForMessagesAsync(conversationId, messageIds, cancellationToken);
    }
}
