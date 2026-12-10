using ChatServer.Modules.Attachments;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

public sealed class AttachmentStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "chat-store-tests", Guid.NewGuid().ToString("N"));
    private readonly LocalDiskAttachmentStore _store;

    public AttachmentStoreTests()
        => _store = new LocalDiskAttachmentStore(Options.Create(new AttachmentStorageOptions { RootPath = _root }));

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("2026/01/../../../x")]
    [InlineData("/etc/passwd")]
    [InlineData("report.pdf")]
    public void User_controlled_names_are_never_valid_keys(string key)
        => Assert.Throws<ArgumentException>(() => _store.Resolve(key));

    [Fact]
    public async Task Generated_keys_round_trip_under_root()
    {
        var key = _store.NewKey(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.StartsWith("2026/12/", key, StringComparison.Ordinal);

        await _store.SaveAsync(key, new MemoryStream([1, 2, 3]), CancellationToken.None);
        await using (var read = _store.OpenRead(key))
        {
            Assert.NotNull(read);
        }

        Assert.True(_store.Delete(key));
        Assert.Null(_store.OpenRead(key));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
