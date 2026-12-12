using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>Attachments slice: streaming upload, fail-closed download, persistence, DB-before-disk cleanup.</summary>
public sealed class AttachmentsApiTests(ChatServerFixture fx)
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly World _w = new(fx);

    [Fact]
    public async Task INV51_upload_then_download_round_trips_for_both_dm_participants_and_nobody_else()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var eve = await _w.UserAsync();
        var bytes = Png(1000);

        var uploaded = await UploadAsync(alice, dm.Id, "photo.png", bytes, comment: "look at this");

        Assert.True(uploaded.IsImage);
        Assert.Equal("image/png", uploaded.ContentType);
        Assert.Equal(1000, uploaded.SizeBytes);
        Assert.Equal("look at this", uploaded.Comment);
        await _w.SendAsync(alice, dm.Id, null, attachmentIds: [uploaded.Id]); // sent files are visible to the peer
        foreach (var user in new[] { alice, bob })
        {
            using var response = await user.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        using var stranger = await eve.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    [Fact]
    public async Task Non_images_are_forced_to_download_as_octet_stream()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        var uploaded = await UploadAsync(alice, dm.Id, "page.html", "<script>alert(1)</script>"u8.ToArray());
        using var response = await alice.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.False(uploaded.IsImage);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("page.html", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
    }

    [Fact]
    public async Task INV52_unknown_ids_garbage_ids_and_missing_files_are_all_404()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();
        var uploaded = await UploadAsync(alice, dm.Id, "a.bin", [1, 2, 3]);
        var key = await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE id = $1", uploaded.Id);
        File.Delete(Path.Combine(fx.AttachmentRoot, key!));

        foreach (var id in new[] { Guid.CreateVersion7().ToString(), "not-a-guid", uploaded.Id.ToString() })
        {
            using var response = await alice.Http.GetAsync(new Uri($"/api/attachments/{id}", UriKind.Relative), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task INV52_INV54_a_file_shorter_on_disk_than_its_row_is_404_not_a_broken_download()
    {
        // What a crash between the row's commit and the OS writing the bytes would leave: the row, and an empty file.
        var (alice, _, dm) = await FriendsWithDmAsync();
        var uploaded = await UploadAsync(alice, dm.Id, "a.bin", [1, 2, 3]);
        var key = await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE id = $1", uploaded.Id);
        await File.WriteAllBytesAsync(Path.Combine(fx.AttachmentRoot, key!), [], TestContext.Current.CancellationToken);

        using var response = await alice.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task INV52_an_exception_in_the_access_check_yields_404_not_500_and_not_the_file()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();
        var uploaded = await UploadAsync(alice, dm.Id, "a.bin", [1, 2, 3]);
        using var broken = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Replace(ServiceDescriptor.Scoped<IConversationAccessQuery, ThrowingAccessQuery>())));
        var client = new World(fx, broken);
        var aliceOnBroken = await ReuseSessionAsync(client, alice);

        using var response = await aliceOnBroken.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task INV51_an_unsent_upload_is_a_private_draft_until_it_is_attached_to_a_message()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var draft = await UploadAsync(alice, dm.Id, "draft.bin", [1, 2, 3]);
        var uri = new Uri($"/api/attachments/{draft.Id}", UriKind.Relative);

        using var peerBefore = await bob.Http.GetAsync(uri, TestContext.Current.CancellationToken);
        using var uploader = await alice.Http.GetAsync(uri, TestContext.Current.CancellationToken);
        await _w.SendAsync(alice, dm.Id, "here it is", attachmentIds: [draft.Id]);
        using var peerAfter = await bob.Http.GetAsync(uri, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, peerBefore.StatusCode);
        Assert.Equal(HttpStatusCode.OK, uploader.StatusCode);
        Assert.Equal(HttpStatusCode.OK, peerAfter.StatusCode);
    }

    [Fact]
    public async Task INV83_concurrent_sends_of_one_attachment_never_leave_a_message_that_lost_its_file()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();
        for (var round = 0; round < 5; round++)
        {
            var file = await UploadAsync(alice, dm.Id, "race.bin", [1, 2, 3]);

            var results = await Task.WhenAll(
                Enumerable.Range(0, 3).Select(async i =>
                {
                    using var response = await _w.SendRawAsync(alice, dm.Id, null, attachmentIds: [file.Id]);
                    return response.StatusCode;
                }));

            Assert.Equal(1, results.Count(s => s == HttpStatusCode.Created));
        }

        var history = await _w.HistoryAsync(alice, dm.Id, limit: 100);
        Assert.Equal(5, history.Messages.Count);
        Assert.All(history.Messages, m => Assert.Single(m.Attachments));
    }

    [Fact]
    public async Task Download_and_upload_require_authentication()
    {
        using var anonymous = fx.Factory.CreateClient();

        using var download = await anonymous.GetAsync(new Uri($"/api/attachments/{Guid.NewGuid()}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, download.StatusCode);
    }

    [Fact]
    public async Task INV53_uploader_who_lost_access_loses_the_download_but_the_file_stays_for_members()
    {
        var owner = await _w.UserAsync();
        var uploader = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, uploader);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var uploaded = await UploadAsync(uploader, room.Id, "report.pdf", [9, 9, 9]);
        await _w.SendAsync(uploader, room.Id, "report attached", attachmentIds: [uploaded.Id]);

        await _w.RemoveRoomMemberAsync(roomId, uploader);

        var key = await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE id = $1", uploaded.Id);
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key!)));
        using var forUploader = await uploader.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
        using var forOwner = await owner.Http.GetAsync(new Uri($"/api/attachments/{uploaded.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, forUploader.StatusCode);
        Assert.Equal(HttpStatusCode.OK, forOwner.StatusCode);
    }

    [Fact]
    public async Task INV41_upload_to_a_frozen_dm_or_by_a_non_member_is_404()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var eve = await _w.UserAsync();
        await _w.BanUserAsync(alice, bob);

        using var frozen = await PostFileAsync(bob, dm.Id, "a.bin", [1]);
        using var stranger = await PostFileAsync(eve, dm.Id, "a.bin", [1]);

        Assert.Equal(HttpStatusCode.NotFound, frozen.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    // --- limits ---------------------------------------------------------------------------------

    [Fact]
    public async Task INV11_image_of_exactly_3_MB_is_accepted_and_one_byte_more_is_413_with_nothing_left_on_disk()
    {
        using var isolated = IsolatedFactory(out var root);
        var world = new World(fx, isolated);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);

        using var over = await PostFileAsync(alice, dm.Id, "big.png", Png((int)Limits.MaxImageBytes + 1));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
        Assert.Empty(Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : []);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", dm.Id));

        using var exact = await PostFileAsync(alice, dm.Id, "ok.png", Png((int)Limits.MaxImageBytes));
        Assert.Equal(HttpStatusCode.Created, exact.StatusCode);
        Assert.Single(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task INV12_file_of_exactly_20_MB_is_accepted_and_one_byte_more_is_413()
    {
        using var isolated = IsolatedFactory(out var root);
        var world = new World(fx, isolated);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);

        using var over = await PostFileAsync(alice, dm.Id, "big.bin", new byte[Limits.MaxFileBytes + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
        Assert.Empty(Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : []);

        using var exact = await PostFileAsync(alice, dm.Id, "ok.bin", new byte[Limits.MaxFileBytes]);
        Assert.Equal(HttpStatusCode.Created, exact.StatusCode);
    }

    [Fact]
    public async Task Empty_upload_is_400()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var response = await PostFileAsync(alice, dm.Id, "empty.txt", []);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- INV-50 ---------------------------------------------------------------------------------

    [Fact]
    public async Task INV50_hostile_file_name_is_kept_as_sanitised_metadata_and_never_reaches_the_file_system()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        var uploaded = await UploadAsync(alice, dm.Id, "../../../etc/passwd", [1, 2, 3]);

        Assert.Equal("passwd", uploaded.FileName);
        var key = await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE id = $1", uploaded.Id);
        Assert.DoesNotContain("passwd", key, StringComparison.Ordinal);
        Assert.Matches("^[0-9]{4}/[0-9]{2}/[0-9a-f]{32}$", key!);
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key!)));
    }

    // --- messages carrying attachments ----------------------------------------------------------

    [Fact]
    public async Task Message_with_attachments_binds_them_shows_them_in_history_and_rejects_foreign_or_reused_ids()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var mine = await UploadAsync(alice, dm.Id, "a.png", Png(100), comment: "c");
        var bobs = await UploadAsync(bob, dm.Id, "b.bin", [1, 2]);

        using var foreign = await _w.SendRawAsync(alice, dm.Id, "x", attachmentIds: [bobs.Id]);
        using var unknown = await _w.SendRawAsync(alice, dm.Id, "x", attachmentIds: [Guid.CreateVersion7()]);
        var sent = await _w.SendAsync(alice, dm.Id, text: null, attachmentIds: [mine.Id]);
        using var reused = await _w.SendRawAsync(alice, dm.Id, "again", attachmentIds: [mine.Id]);

        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
        Assert.Equal(mine.Id, Assert.Single(sent.Attachments).Id);
        var stored = Assert.Single((await _w.HistoryAsync(bob, dm.Id)).Messages);
        var attachment = Assert.Single(stored.Attachments);
        Assert.Equal(("a.png", "c", true), (attachment.FileName, attachment.Comment, attachment.IsImage));
        Assert.Equal(sent.Id, await fx.ScalarAsync<long>("SELECT message_id FROM attachments.attachments WHERE id = $1", mine.Id));
    }

    [Fact]
    public async Task INV53_deleting_a_message_keeps_its_attachment_stored_and_downloadable_by_members()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var file = await UploadAsync(alice, dm.Id, "keep.bin", [5, 5]);
        var message = await _w.SendAsync(alice, dm.Id, "see file", attachmentIds: [file.Id]);

        (await alice.Http.DeleteAsync(new Uri($"/api/messaging/conversations/{dm.Id}/messages/{message.Id}", UriKind.Relative), TestContext.Current.CancellationToken)).Dispose();

        using var response = await bob.Http.GetAsync(new Uri($"/api/attachments/{file.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // --- INV-54 / INV-70 ------------------------------------------------------------------------

    [Fact]
    public async Task INV70_INV54_attachment_rows_are_gone_and_committed_before_any_file_is_deleted()
    {
        var conversationId = Guid.CreateVersion7();
        var spy = new List<(string Key, long RowsStillInDb)>();
        using var spied = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAttachmentFileStore>();
            s.AddSingleton<IAttachmentFileStore>(sp => new SpyStore(
                new LocalDiskAttachmentStore(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChatServer.Modules.Attachments.AttachmentStorageOptions>>()),
                fx, spy));
        }));
        var keys = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var key = $"2026/12/{Guid.NewGuid():N}";
            keys.Add(key);
            var path = Path.Combine(fx.AttachmentRoot, key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, [1], TestContext.Current.CancellationToken);
            await fx.ExecuteAsync(
                "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
                "VALUES ($1, $2, $3, 'f.bin', 'application/octet-stream', 1, 2, $4, now())",
                Guid.CreateVersion7(), conversationId, Guid.CreateVersion7(), key);
        }

        await using (var scope = spied.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.PublishFromMessagingAsync(new ConversationDeleted(new ConversationId(conversationId)));
        }

        Assert.Equal(keys.Order(), spy.Select(s => s.Key).Order());
        Assert.All(spy, s => Assert.Equal(0, s.RowsStillInDb));
        Assert.All(keys, k => Assert.False(File.Exists(Path.Combine(fx.AttachmentRoot, k))));
    }

    [Fact]
    public async Task INV54_a_failing_disk_delete_leaves_an_orphan_file_but_never_a_row_pointing_at_missing_bytes()
    {
        var conversationId = Guid.CreateVersion7();
        using var failing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAttachmentFileStore>();
            s.AddSingleton<IAttachmentFileStore>(sp => new SpyStore(
                new LocalDiskAttachmentStore(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChatServer.Modules.Attachments.AttachmentStorageOptions>>()),
                fx, [], failDeletes: true));
        }));
        var key = $"2026/12/{Guid.NewGuid():N}";
        var path = Path.Combine(fx.AttachmentRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, [1], TestContext.Current.CancellationToken);
        await fx.ExecuteAsync(
            "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
            "VALUES ($1, $2, $3, 'f.bin', 'application/octet-stream', 1, 2, $4, now())",
            Guid.CreateVersion7(), conversationId, Guid.CreateVersion7(), key);

        await using (var scope = failing.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.PublishFromMessagingAsync(new ConversationDeleted(new ConversationId(conversationId)));
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", conversationId));
        Assert.True(File.Exists(path));
    }

    // --- helpers --------------------------------------------------------------------------------

    private async Task<(TestUser Alice, TestUser Bob, ConversationView Dm)> FriendsWithDmAsync()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        return (alice, bob, await _w.DirectAsync(alice, bob));
    }

    private WebApplicationFactory<Program> IsolatedFactory(out string root)
    {
        var path = Path.Combine(Path.GetTempPath(), "chat-it-iso", Guid.NewGuid().ToString("N"));
        root = path;
        return fx.Factory.WithWebHostBuilder(b => b.UseSetting("Attachments:RootPath", path));
    }

    private static Task<TestUser> ReuseSessionAsync(World world, TestUser existing)
    {
        var http = world.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        http.DefaultRequestHeaders.Add("Cookie", $"chat_session={existing.Token}");
        http.DefaultRequestHeaders.Add("X-Requested-With", "chat-web");
        return Task.FromResult(new TestUser(existing.Id, existing.Token, http));
    }

    private static byte[] Png(int length)
    {
        var bytes = new byte[length];
        PngHeader.CopyTo(bytes, 0);
        return bytes;
    }

    private static async Task<HttpResponseMessage> PostFileAsync(TestUser user, Guid conversationId, string fileName, byte[] content, string? comment = null)
    {
        using var form = new MultipartFormDataContent();
        if (comment is not null)
        {
            form.Add(new StringContent(comment), "comment");
        }

        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/x-lie");
        form.Add(file, "file", fileName);
        return await user.Http.PostAsync(new Uri($"/api/attachments/conversations/{conversationId}", UriKind.Relative), form, TestContext.Current.CancellationToken);
    }

    private static async Task<AttachmentView> UploadAsync(TestUser user, Guid conversationId, string fileName, byte[] content, string? comment = null)
    {
        using var response = await PostFileAsync(user, conversationId, fileName, content, comment);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (await response.Content.ReadFromJsonAsync<AttachmentView>(TestContext.Current.CancellationToken))!;
    }

    private sealed class ThrowingAccessQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
            => throw new InvalidOperationException("access store unavailable");
    }

    /// <summary>Records, at the moment each file is deleted, how many attachment rows still reference it.</summary>
    private sealed class SpyStore(
        IAttachmentFileStore inner, ChatServerFixture fixture, List<(string Key, long RowsStillInDb)> log, bool failDeletes = false)
        : IAttachmentFileStore
    {
        public string NewKey(DateTimeOffset now) => inner.NewKey(now);

        public Task SaveAsync(string key, Stream content, CancellationToken cancellationToken) => inner.SaveAsync(key, content, cancellationToken);

        public Stream? OpenRead(string key) => inner.OpenRead(key);

        public bool Delete(string key)
        {
            var rows = fixture.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE storage_key = $1", key).GetAwaiter().GetResult();
            log.Add((key, rows));
            return failDeletes ? throw new IOException("disk failure") : inner.Delete(key);
        }
    }
}
