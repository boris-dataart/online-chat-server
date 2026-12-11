using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-102 (ADR-0038): each user may upload at most <c>Attachments:UploadBudgetBytes</c> in any rolling
/// <c>Attachments:UploadBudgetWindowMinutes</c>, and every upload counts as at least 4 KiB. An upload past the budget is
/// refused 429 with <c>Retry-After</c>, and nothing it sent is kept. These hosts use a small budget and a clock the test moves.
/// </summary>
public sealed class UploadBudgetTests(ChatServerFixture fx)
{
    private const int MaxFile = 8_000;
    private const int Budget = 12_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV102_an_upload_that_would_pass_the_budget_is_refused_429_with_retry_after_and_its_file_is_removed()
    {
        var (host, files, _) = Host();
        using var __ = host;
        var w = new World(fx, host);
        var (alice, dm) = await ChatAsync(w);

        await AcceptedAsync(alice, dm, 7_000);
        using var refused = await UploadAsync(alice, dm, 8_000); // 7 000 + 8 000 > 12 000, known only once the body is read

        await AssertRefusedAsync(refused, retryAfterSeconds: 3600); // when the 7 000 leave the window, 8 000 fit
        Assert.Equal(1L, await RowsAsync(alice));
        var refusedKey = Assert.Single(files.Saved.Except(await KeysAsync(alice)));
        Assert.Contains(refusedKey, files.Deleted);
        Assert.False(File.Exists(Path.Combine(fx.AttachmentRoot, refusedKey)));
    }

    [Fact]
    public async Task INV102_a_user_whose_budget_cannot_take_even_the_smallest_upload_is_refused_before_the_body_is_stored()
    {
        var (host, files, _) = Host();
        using var __ = host;
        var w = new World(fx, host);
        var (alice, dm) = await ChatAsync(w);
        await AcceptedAsync(alice, dm, 7_000);
        await AcceptedAsync(alice, dm, 4_000); // counts 4 096: 11 096 used
        var savedBefore = files.Saved.Count;

        using var refused = await UploadAsync(alice, dm, 1);

        await AssertRefusedAsync(refused, retryAfterSeconds: 3600);
        Assert.Equal(savedBefore, files.Saved.Count); // nothing was written for the refused request
    }

    [Fact]
    public async Task INV102_the_budget_frees_as_uploads_leave_the_rolling_window()
    {
        var (host, _, clock) = Host();
        using var __ = host;
        var w = new World(fx, host);
        var (alice, dm) = await ChatAsync(w);
        await AcceptedAsync(alice, dm, 7_000);
        clock.Advance(TimeSpan.FromMinutes(10));
        await AcceptedAsync(alice, dm, 5_000); // exactly the budget

        clock.Advance(TimeSpan.FromMinutes(49));
        using (var refused = await UploadAsync(alice, dm, 4_096))
        {
            await AssertRefusedAsync(refused, retryAfterSeconds: 60); // the 7 000 leave in one minute
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        await AcceptedAsync(alice, dm, 7_000); // 5 000 + 7 000 fit again
    }

    [Fact]
    public async Task INV102_the_budget_is_per_user()
    {
        var (host, _, _) = Host();
        using var __ = host;
        var w = new World(fx, host);
        var (alice, dm) = await ChatAsync(w);
        await AcceptedAsync(alice, dm, 7_000);
        await AcceptedAsync(alice, dm, 4_000); // 11 096 used: not even the smallest upload fits
        using (var refused = await UploadAsync(alice, dm, 1))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        }

        var bob = await w.UserAsync();
        var carol = await w.UserAsync();
        await w.BefriendAsync(bob, carol);
        var other = (await w.DirectAsync(bob, carol)).Id;
        await AcceptedAsync(bob, other, 8_000);
    }

    [Fact]
    public async Task INV102_every_upload_counts_as_at_least_4_KiB_so_tiny_files_cannot_flood_the_volume()
    {
        var (host, _, _) = Host();
        using var __ = host;
        var w = new World(fx, host);
        var (alice, dm) = await ChatAsync(w);

        await AcceptedAsync(alice, dm, 1);
        await AcceptedAsync(alice, dm, 1);
        using var refused = await UploadAsync(alice, dm, 1); // 3 × 4 096 > 12 000

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    [Fact]
    public async Task INV102_parallel_uploads_never_take_more_than_the_budget()
    {
        var (host, _, _) = Host();
        using var __ = host;
        var w = new World(fx, host);
        var (alice, dm) = await ChatAsync(w);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => UploadAsync(alice, dm, 5_000)));
        try
        {
            Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Created)); // 2 × 5 000 fit, a third would not
            Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
            Assert.Equal(2L, await RowsAsync(alice));
        }
        finally
        {
            foreach (var r in responses)
            {
                r.Dispose();
            }
        }
    }

    // --- helpers --------------------------------------------------------------------------------

    private (WebApplicationFactory<Program> Host, RecordingStore Files, ManualClock Clock) Host()
    {
        var clock = new ManualClock();
        var host = fx.Isolated(
            clock,
            inline: true,
            s =>
            {
                var inner = s.Single(d => d.ServiceType == typeof(IAttachmentFileStore));
                s.RemoveAll<IAttachmentFileStore>();
                s.AddSingleton<IAttachmentFileStore>(sp =>
                    new RecordingStore((IAttachmentFileStore)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)));
            },
            ("Attachments:MaxFileBytes", MaxFile.ToString(CultureInfo.InvariantCulture)),
            ("Attachments:MaxImageBytes", MaxFile.ToString(CultureInfo.InvariantCulture)), // the budget must fit the largest of both
            ("Attachments:UploadBudgetBytes", Budget.ToString(CultureInfo.InvariantCulture)),
            ("Attachments:UploadBudgetWindowMinutes", "60"));
        return (host, (RecordingStore)host.Services.GetRequiredService<IAttachmentFileStore>(), clock);
    }

    private static async Task<(TestUser Alice, Guid Dm)> ChatAsync(World w)
    {
        var alice = await w.UserAsync();
        var bob = await w.UserAsync();
        await w.BefriendAsync(alice, bob);
        return (alice, (await w.DirectAsync(alice, bob)).Id);
    }

    private static async Task AcceptedAsync(TestUser user, Guid conversationId, int size)
    {
        using var response = await UploadAsync(user, conversationId, size);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<HttpResponseMessage> UploadAsync(TestUser user, Guid conversationId, int size)
    {
        using var form = new MultipartFormDataContent();
        var bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        bytes[0] = 0; // never a known image or text signature: a binary file, limited by MaxFileBytes
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "data.bin");
        return await user.Http.PostAsync(new Uri($"/api/attachments/conversations/{conversationId}", UriKind.Relative), form, Ct);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, int retryAfterSeconds)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(retryAfterSeconds), response.Headers.RetryAfter?.Delta);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("upload_budget_exceeded", body.GetProperty("code").GetString());
        Assert.Equal(retryAfterSeconds, body.GetProperty("retryAfterSeconds").GetInt32());
    }

    private Task<long> RowsAsync(TestUser user)
        => fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE uploader_id = $1", user.Id);

    private async Task<string[]> KeysAsync(TestUser user)
    {
        await using var conn = await fx.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT storage_key FROM attachments.attachments WHERE uploader_id = $1";
        cmd.Parameters.Add(new Npgsql.NpgsqlParameter { Value = user.Id });
        var keys = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }

        return [.. keys];
    }

    /// <summary>The real store, recording which keys were written and deleted.</summary>
    private sealed class RecordingStore(IAttachmentFileStore inner) : IAttachmentFileStore
    {
        public ConcurrentQueue<string> Saved { get; } = new();

        public ConcurrentQueue<string> Deleted { get; } = new();

        public string NewKey(DateTimeOffset now) => inner.NewKey(now);

        public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken)
        {
            Saved.Enqueue(key);
            await inner.SaveAsync(key, content, cancellationToken);
        }

        public Stream? OpenRead(string key) => inner.OpenRead(key);

        public bool Delete(string key)
        {
            Deleted.Enqueue(key);
            return inner.Delete(key);
        }
    }
}
