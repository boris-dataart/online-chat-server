using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatServer.Modules.Attachments.Application;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-101 (ADR-0031; the spec and ADR-0029 set no retention): a draft not attached to a message within the retention window is deleted. The Host's polling loop is off in tests
/// (<c>Attachments:DraftSweepEnabled=false</c>), so each test drives one sweep by hand and ages rows with SQL.
/// </summary>
public sealed class DraftUploadSweepTests(ChatServerFixture fx)
{
    private readonly World _w = new(fx);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV54_draft_sweep_deletes_row_before_file()
    {
        var spy = new List<(string Key, long RowsStillInDb)>();
        using var spied = SpiedFactory(spy);
        var (alice, dm) = await AliceWithDmAsync();
        var drafts = new[] { await UploadAsync(alice, dm), await UploadAsync(alice, dm), await UploadAsync(alice, dm) };
        foreach (var d in drafts)
        {
            await AgeAsync(d, TimeSpan.FromHours(25));
        }

        var keys = new List<string>();
        foreach (var d in drafts)
        {
            keys.Add(await KeyAsync(d));
        }

        Assert.Equal(3, await SweepAsync(spied));

        Assert.Equal(keys.Order(), spy.Select(s => s.Key).Order());
        Assert.All(spy, s => Assert.Equal(0, s.RowsStillInDb));
        Assert.All(keys, k => Assert.False(File.Exists(Path.Combine(fx.AttachmentRoot, k))));
        foreach (var d in drafts)
        {
            Assert.Equal(0L, await CountAsync(d));
        }
    }

    [Fact]
    public async Task INV54_a_failing_disk_delete_during_the_sweep_leaves_an_orphan_file_but_never_a_row_pointing_at_missing_bytes()
    {
        using var failing = SpiedFactory([], failDeletes: true);
        var (alice, dm) = await AliceWithDmAsync();
        var draft = await UploadAsync(alice, dm);
        var key = await KeyAsync(draft);
        await AgeAsync(draft, TimeSpan.FromHours(25));

        Assert.Equal(1, await SweepAsync(failing)); // the failure is logged, the tick carries on

        Assert.Equal(0L, await CountAsync(draft));
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key)));
    }

    [Fact]
    public async Task INV101_a_draft_younger_than_the_window_is_kept_with_its_file()
    {
        var (alice, dm) = await AliceWithDmAsync();
        var draft = await UploadAsync(alice, dm);
        var key = await KeyAsync(draft);
        await AgeAsync(draft, TimeSpan.FromHours(23));

        await SweepAsync(fx.Factory);

        Assert.Equal(1L, await CountAsync(draft));
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key)));
        using var download = await alice.Http.GetAsync(new Uri($"/api/attachments/{draft}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task INV101_a_swept_draft_can_no_longer_be_sent_or_downloaded()
    {
        var (alice, dm) = await AliceWithDmAsync();
        var draft = await UploadAsync(alice, dm);
        await AgeAsync(draft, TimeSpan.FromHours(25));

        await SweepAsync(fx.Factory);

        using var download = await alice.Http.GetAsync(new Uri($"/api/attachments/{draft}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        using var send = await alice.Http.PostAsJsonAsync(
            new Uri($"/api/messaging/conversations/{dm}/messages", UriKind.Relative),
            new { text = "late", attachmentIds = new[] { draft } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, send.StatusCode); // attachment_invalid, like any missing draft
    }

    [Fact]
    public async Task INV53_an_attachment_bound_to_a_message_is_kept_however_old()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var dm = await _w.DirectAsync(alice, bob);
        var file = await UploadAsync(alice, dm.Id);
        var key = await KeyAsync(file);
        await _w.SendAsync(alice, dm.Id, "see file", attachmentIds: [file]);
        await AgeAsync(file, TimeSpan.FromDays(30));

        await SweepAsync(fx.Factory);

        Assert.Equal(1L, await CountAsync(file));
        Assert.True(File.Exists(Path.Combine(fx.AttachmentRoot, key)));
        using var response = await bob.Http.GetAsync(new Uri($"/api/attachments/{file}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task INV101_a_claimed_draft_is_kept_while_a_committed_message_may_still_wait_for_its_binding()
    {
        var (alice, dm) = await AliceWithDmAsync();
        var live = await UploadAsync(alice, dm);
        var expired = await UploadAsync(alice, dm);
        var dead = await UploadAsync(alice, dm);
        foreach (var d in new[] { live, expired, dead })
        {
            await AgeAsync(d, TimeSpan.FromHours(30));
        }

        // A live claim, a claim that expired an hour ago (binding event maybe still pending) and one that ran out 25 hours ago.
        await ClaimAsync(live, TimeSpan.FromMinutes(5));
        await ClaimAsync(expired, -TimeSpan.FromHours(1));
        await ClaimAsync(dead, -TimeSpan.FromHours(25));

        Assert.Equal(1, await SweepAsync(fx.Factory));

        Assert.Equal(1L, await CountAsync(live));
        Assert.Equal(1L, await CountAsync(expired));
        Assert.Equal(0L, await CountAsync(dead));
    }

    [Fact]
    public async Task INV101_the_sweep_works_through_a_backlog_in_bounded_batches()
    {
        var (alice, dm) = await AliceWithDmAsync();
        var drafts = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var d = await UploadAsync(alice, dm);
            await AgeAsync(d, TimeSpan.FromHours(25));
            drafts.Add(d);
        }

        Assert.Equal(5, await SweepAsync(fx.Factory, batchSize: 2));

        foreach (var d in drafts)
        {
            Assert.Equal(0L, await CountAsync(d));
        }
    }

    [Fact]
    public async Task INV101_the_retention_window_is_configurable_and_its_clock_is_injected()
    {
        // The clock starts two hours in the past, so the sweep's cutoff (an hour before it) lies before every draft that
        // other tests in this shared database have uploaded and never reaches them.
        var clock = new ManualClock();
        clock.Advance(-TimeSpan.FromHours(2));
        using var factory = fx.Isolated(clock, inline: true, settings: ("Attachments:DraftRetentionHours", "1"));
        var world = new World(fx, factory);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        var dm = await world.DirectAsync(alice, bob);
        var draft = await UploadAsync(alice, dm.Id);

        clock.Advance(TimeSpan.FromMinutes(59));
        await SweepAsync(factory); // may also take drafts that sibling tests aged on purpose; only this draft is asserted
        Assert.Equal(1L, await CountAsync(draft));

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await SweepAsync(factory) >= 1); // also drafts that sibling tests aged and kept on purpose
        Assert.Equal(0L, await CountAsync(draft));
    }

    // --- helpers --------------------------------------------------------------------------------

    private async Task<(TestUser Alice, Guid Dm)> AliceWithDmAsync()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        return (alice, (await _w.DirectAsync(alice, bob)).Id);
    }

    private static Task<int> SweepAsync(WebApplicationFactory<Program> factory, int batchSize = DraftUploadSweeper.DefaultBatchSize)
        => factory.Services.GetServices<IHostedService>().OfType<DraftUploadSweeper>().Single().SweepOnceAsync(Ct, batchSize);

    private WebApplicationFactory<Program> SpiedFactory(List<(string Key, long RowsStillInDb)> spy, bool failDeletes = false)
        => fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAttachmentFileStore>();
            s.AddSingleton<IAttachmentFileStore>(sp => new SpyStore(
                new LocalDiskAttachmentStore(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChatServer.Modules.Attachments.AttachmentStorageOptions>>()),
                fx, spy, failDeletes));
        }));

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

    private Task ClaimAsync(Guid id, TimeSpan expiresIn)
        => fx.ExecuteAsync(
            "UPDATE attachments.attachments SET claim_token = $2, claim_expires_at = now() + $3 WHERE id = $1", id, Guid.NewGuid(), expiresIn);

    private async Task<string> KeyAsync(Guid id) => (await fx.ScalarAsync<string>("SELECT storage_key FROM attachments.attachments WHERE id = $1", id))!;

    private Task<long> CountAsync(Guid id) => fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE id = $1", id);

    /// <summary>Records, at the moment each file is deleted, how many attachment rows still reference it.</summary>
    private sealed class SpyStore(
        IAttachmentFileStore inner, ChatServerFixture fixture, List<(string Key, long RowsStillInDb)> log, bool failDeletes)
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
