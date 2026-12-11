using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatServer.Modules.Attachments;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Modules.Messaging.Application;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-101 (spec §2.6.5, §5; ADR-0035): an uploaded file persists unless its room is deleted. An unsent draft is never
/// deleted by age. The hosted-service guard is what enforces that nothing deletes attachments in the background; the
/// age test shows that request handling does not look at age either: a 400-day-old draft can still be sent.
/// </summary>
public sealed class DraftUploadPersistenceTests(ChatServerFixture fx)
{
    private readonly World _w = new(fx);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void INV101_no_hosted_service_works_on_attachments_except_the_inbox_marker_retention()
    {
        // A hosted service counts as the module's when its own type or any type argument comes from the Attachments
        // assembly, so a Shared generic such as DeletedUserSweepService<T> or RetentionBackgroundService<T> closed over an
        // Attachments type is caught too. The one allowed is the inbox-marker retention (ADR-0023): it purges
        // attachments.inbox_messages, never attachment rows or files.
        var attachments = typeof(AttachmentsModule).Assembly;
        var allowed = typeof(RetentionBackgroundService<AttachmentsDbContext>);

        var hosted = fx.Factory.Services.GetServices<IHostedService>().Select(s => s.GetType()).ToList();
        var touchingAttachments = hosted.Where(t => t.Assembly == attachments || t.GetGenericArguments().Any(a => a.Assembly == attachments)).ToList();

        Assert.Equal([allowed], touchingAttachments); // also fails if the allowed one disappears, so the allowance cannot go stale
    }

    [Fact]
    public async Task INV101_an_unsent_draft_is_kept_however_old_with_its_file_and_can_still_be_sent()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var dm = (await _w.DirectAsync(alice, bob)).Id;
        var draft = await UploadAsync(alice, dm);
        var key = await KeyAsync(draft);
        await AgeAsync(draft, TimeSpan.FromDays(400));

        Assert.Equal(1L, await CountAsync(draft));
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key)));
        using (var own = await alice.Http.GetAsync(new Uri($"/api/attachments/{draft}", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }

        await _w.SendAsync(alice, dm, "found it", attachmentIds: [draft]);

        using var peer = await bob.Http.GetAsync(new Uri($"/api/attachments/{draft}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, peer.StatusCode);
    }

    [Fact]
    public async Task INV70_INV101_a_draft_in_a_deleted_room_is_deleted_with_the_room()
    {
        var owner = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        var conversation = (await _w.RoomConversationAsync(owner, roomId)).Id;
        var draft = await UploadAsync(owner, conversation);
        var key = await KeyAsync(draft);

        using (var delete = await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        await Eventually(async () => await CountAsync(draft) == 0 && !File.Exists(Path.Combine(fx.AttachmentRoot, key)));
    }

    [Fact]
    public async Task INV70_INV101_an_upload_that_races_its_room_deletion_leaves_no_row_and_no_file()
    {
        var race = await RaceUploadAgainstRoomDeletionAsync();
        using var host = race.Host;
        using var response = race.Response;

        Assert.Equal(HttpStatusCode.NotFound, race.Response.StatusCode);
        Assert.Equal(3, race.Checks); // the endpoint's, the one before the insert, and the one after the commit
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", race.Conversation));
        Assert.Empty(FilesOnDisk().Except(race.FilesBefore));
    }

    [Fact]
    public async Task INV70_INV54_an_upload_whose_undo_fails_keeps_its_file_with_its_row_and_still_answers_404()
    {
        // The undo after the commit is best effort (ADR-0035): when its row delete fails, the file must stay with its row
        // (INV-54) and the client still gets the same 404, not a 500.
        var race = await RaceUploadAgainstRoomDeletionAsync(failAttachmentDeletes: true);
        using var host = race.Host;
        using var response = race.Response;

        Assert.Equal(HttpStatusCode.NotFound, race.Response.StatusCode);
        var key = await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE conversation_id = $1", race.Conversation);
        Assert.NotNull(key);
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key)));

        // Clean up what an operator would, so the orphan does not outlive this test.
        await fx.ExecuteAsync("DELETE FROM attachments.attachments WHERE conversation_id = $1", race.Conversation);
        File.Delete(Path.Combine(fx.AttachmentRoot, key));
    }

    private sealed record UploadRace(WebApplicationFactory<Program> Host, HttpResponseMessage Response, Guid Conversation, string[] FilesBefore, int Checks);

    /// <summary>
    /// Uploads to a room and deletes the room inside the upload. The endpoint checks access before streaming (1st check),
    /// StoreAsync again just before the insert (2nd). Right after the 2nd says yes, the room is deleted and its whole cascade
    /// runs to the end, so the attachments cleanup finds no row yet. Only then does the insert go ahead: the worst
    /// interleaving. The caller disposes the host and the response.
    /// </summary>
    private async Task<UploadRace> RaceUploadAgainstRoomDeletionAsync(bool failAttachmentDeletes = false)
    {
        var owner = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        var conversation = (await _w.RoomConversationAsync(owner, roomId)).Id;
        const string cleanup = "ChatServer.Modules.Attachments.Application.ConversationDeletedHandler";
        var cleanupsBefore = await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.inbox_messages WHERE handler = $1", cleanup);
        var filesBefore = FilesOnDisk();

        var checks = 0;
        var cascadeFinished = false;
        var racing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.Replace(ServiceDescriptor.Scoped<IConversationAccessQuery>(sp => new HookedAccessQuery(
                ActivatorUtilities.CreateInstance<ConversationAccessQuery>(sp),
                afterCheck: async () =>
                {
                    if (Interlocked.Increment(ref checks) != 2)
                    {
                        return;
                    }

                    // The room is deleted through the shared host, so its cascade never meets the failing interceptor below.
                    using (var delete = await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}", UriKind.Relative), Ct))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
                    }

                    await Eventually(async () =>
                        await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.inbox_messages WHERE handler = $1", cleanup) > cleanupsBefore);
                    cascadeFinished = true;
                })));
            if (failAttachmentDeletes)
            {
                s.ConfigureDbContext<AttachmentsDbContext>(o => o.AddInterceptors(new FailAttachmentDeletes()));
            }
        }));
        var uploader = ReuseSession(racing, owner);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent([1, 2, 3, 4]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "late.bin");
        var response = await uploader.PostAsync(new Uri($"/api/attachments/conversations/{conversation}", UriKind.Relative), form, Ct);

        Assert.True(cascadeFinished, "The room deletion did not run inside the upload.");
        return new UploadRace(racing, response, conversation, filesBefore, checks);
    }

    /// <summary>Fails every DELETE on attachment rows, as a dropped connection would.</summary>
    private sealed class FailAttachmentDeletes : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            => command.CommandText.Contains("DELETE FROM attachments.attachments", StringComparison.Ordinal)
                ? throw new InvalidOperationException("Simulated database fault.")
                : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    // --- helpers --------------------------------------------------------------------------------

    private static async Task<Guid> UploadAsync(TestUser user, Guid conversationId)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent([1, 2, 3, (byte)Random.Shared.Next(256)]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "draft.bin");
        using var response = await user.Http.PostAsync(new Uri($"/api/attachments/conversations/{conversationId}", UriKind.Relative), form, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<AttachmentView>(Ct))!.Id;
    }

    private Task AgeAsync(Guid id, TimeSpan age)
        => fx.ExecuteAsync("UPDATE attachments.attachments SET created_at = now() - $2 WHERE id = $1", id, age);

    private async Task<string> KeyAsync(Guid id) => (await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE id = $1", id))!;

    private Task<long> CountAsync(Guid id) => fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE id = $1", id);

    private string[] FilesOnDisk()
        => Directory.Exists(fx.AttachmentRoot)
            ? [.. Directory.EnumerateFiles(fx.AttachmentRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)]
            : [];

    private static HttpClient ReuseSession(WebApplicationFactory<Program> factory, TestUser user)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        http.DefaultRequestHeaders.Add("Cookie", $"chat_session={user.Token}");
        http.DefaultRequestHeaders.Add("X-Requested-With", "chat-web");
        return http;
    }

    /// <summary>The real access check, then a hook that runs after each answer and before the caller sees it.</summary>
    private sealed class HookedAccessQuery(IConversationAccessQuery inner, Func<Task> afterCheck) : IConversationAccessQuery
    {
        public async Task<ConversationAccess> GetAccessAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
        {
            var access = await inner.GetAccessAsync(conversationId, userId, cancellationToken);
            await afterCheck();
            return access;
        }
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
}
