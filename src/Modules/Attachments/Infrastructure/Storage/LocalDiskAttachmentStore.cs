using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Attachments.Infrastructure.Storage;

internal interface IAttachmentFileStore
{
    string NewKey(DateTimeOffset now);

    Task SaveAsync(string key, Stream content, CancellationToken cancellationToken);

    Stream? OpenRead(string key);

    bool Delete(string key);
}

/// <summary>
/// Stores bytes at <c>{root}/{yyyy}/{MM}/{uuid}</c>. Keys are generated server-side and validated
/// before every path operation, so user input (file names) can never reach the file system.
/// </summary>
internal sealed partial class LocalDiskAttachmentStore(IOptions<AttachmentStorageOptions> options) : IAttachmentFileStore
{
    private readonly string _root = Path.GetFullPath(options.Value.RootPath);

    public string NewKey(DateTimeOffset now)
        => FormattableString.Invariant($"{now:yyyy}/{now:MM}/{Guid.CreateVersion7():N}");

    public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(file, cancellationToken);

        // On disk before the caller commits the row (INV-54): the database forces its commit to disk, so without this a crash
        // could keep the row and lose the bytes the OS had not written yet.
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
    }

    public Stream? OpenRead(string key)
    {
        var path = Resolve(key);
        return File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
    }

    public bool Delete(string key)
    {
        var path = Resolve(key);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    internal string Resolve(string key)
    {
        if (!KeyPattern().IsMatch(key))
        {
            throw new ArgumentException("Invalid attachment storage key.", nameof(key));
        }

        var full = Path.GetFullPath(Path.Combine(_root, key));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("Storage key escapes the attachment root.", nameof(key));
        }

        return full;
    }

    [GeneratedRegex("^[0-9]{4}/[0-9]{2}/[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}
