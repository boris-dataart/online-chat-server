using System.Globalization;
using System.Text;
using ChatServer.Shared.Primitives;

namespace ChatServer.Modules.Attachments.Domain;

internal readonly record struct DetectedKind(AttachmentKind Kind, string ContentType);

/// <summary>
/// Decides image vs. file from the bytes, never from the client's content type or extension (INV-11, INV-12).
/// Only formats browsers render safely inline count as images; SVG and HTML are plain files.
/// </summary>
internal static class AttachmentKindDetector
{
    public const int HeaderLength = 16;

    private static readonly DetectedKind Generic = new(AttachmentKind.File, "application/octet-stream");

    public static DetectedKind Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return new DetectedKind(AttachmentKind.Image, "image/png");
        }

        if (header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
        {
            return new DetectedKind(AttachmentKind.Image, "image/jpeg");
        }

        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
        {
            return new DetectedKind(AttachmentKind.Image, "image/gif");
        }

        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return new DetectedKind(AttachmentKind.Image, "image/webp");
        }

        return Generic;
    }
}

internal static class UploadLimits
{
    /// <summary>INV-11 / INV-12: the configured cap, which options validation keeps at or below the spec.</summary>
    public static long For(AttachmentKind kind, AttachmentStorageOptions options) => kind switch
    {
        AttachmentKind.Image => Math.Min(options.MaxImageBytes, Limits.MaxImageBytes),
        AttachmentKind.File => Math.Min(options.MaxFileBytes, Limits.MaxFileBytes),
        _ => 0,
    };
}

/// <summary>INV-50: the client's file name is metadata only, so it is reduced to a plain, bounded display name.</summary>
internal static class AttachmentName
{
    public static string Sanitize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "file";
        }

        var lastSeparator = raw.LastIndexOfAny(['/', '\\']);
        var name = lastSeparator >= 0 ? raw[(lastSeparator + 1)..] : raw;
        var cleaned = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            // Control and format characters (incl. bidi overrides such as U+202E) are dropped: they spoof display names.
            if (!char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
            {
                cleaned.Append(c);
            }
        }

        var result = cleaned.ToString().Trim();
        if (result.Length == 0)
        {
            return "file";
        }

        if (result.Length <= Limits.MaxFileNameLength)
        {
            return result;
        }

        // Never cut a surrogate pair in half: PostgreSQL would reject the invalid UTF-16.
        var cut = char.IsHighSurrogate(result[Limits.MaxFileNameLength - 1]) ? Limits.MaxFileNameLength - 1 : Limits.MaxFileNameLength;
        return result[..cut];
    }
}
