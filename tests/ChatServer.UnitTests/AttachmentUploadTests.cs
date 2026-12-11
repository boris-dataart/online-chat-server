using ChatServer.Modules.Attachments;
using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Primitives;

namespace ChatServer.UnitTests;

/// <summary>INV-11, INV-12, INV-50: upload kind detection, size caps and name handling.</summary>
public sealed class AttachmentUploadTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] Gif = "GIF89a\0\0\0\0\0\0"u8.ToArray();
    private static readonly byte[] WebP = "RIFF\0\0\0\0WEBP"u8.ToArray();

    [Theory]
    [MemberData(nameof(ImageHeaders))]
    public void INV11_image_signatures_are_detected_regardless_of_what_the_client_claims(byte[] header, string contentType)
    {
        var detected = AttachmentKindDetector.Detect(header);

        Assert.Equal(AttachmentKind.Image, detected.Kind);
        Assert.Equal(contentType, detected.ContentType);
    }

    public static TheoryData<byte[], string> ImageHeaders() => new()
    {
        { Png, "image/png" },
        { Jpeg, "image/jpeg" },
        { Gif, "image/gif" },
        { WebP, "image/webp" },
    };

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>")]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("MZ-not-an-image")]
    [InlineData("")]
    public void INV12_anything_else_is_a_generic_file_served_as_octet_stream(string text)
    {
        var detected = AttachmentKindDetector.Detect(System.Text.Encoding.UTF8.GetBytes(text));

        Assert.Equal(AttachmentKind.File, detected.Kind);
        Assert.Equal("application/octet-stream", detected.ContentType);
    }

    [Fact]
    public void INV11_INV12_size_cap_depends_on_kind_and_follows_the_options()
    {
        var options = new AttachmentStorageOptions { MaxImageBytes = 1000, MaxFileBytes = 5000 };

        Assert.Equal(1000, UploadLimits.For(AttachmentKind.Image, options));
        Assert.Equal(5000, UploadLimits.For(AttachmentKind.File, options));
        Assert.Equal(Limits.MaxImageBytes, UploadLimits.For(AttachmentKind.Image, new AttachmentStorageOptions()));
        Assert.Equal(Limits.MaxFileBytes, UploadLimits.For(AttachmentKind.File, new AttachmentStorageOptions()));
    }

    [Fact]
    public async Task INV12_capped_stream_stops_at_the_limit_and_reports_overflow()
    {
        var prefix = new byte[] { 1, 2, 3 };
        using var rest = new MemoryStream(new byte[100]);
        await using var capped = new CappedStream(prefix, rest, limit: 50);
        using var sink = new MemoryStream();

        await capped.CopyToAsync(sink, TestContext.Current.CancellationToken);

        Assert.True(capped.Exceeded);
        Assert.Equal(50, sink.Length);
    }

    [Fact]
    public async Task INV12_capped_stream_accepts_exactly_the_limit()
    {
        var prefix = new byte[] { 1, 2, 3 };
        using var rest = new MemoryStream(new byte[47]);
        await using var capped = new CappedStream(prefix, rest, limit: 50);
        using var sink = new MemoryStream();

        await capped.CopyToAsync(sink, TestContext.Current.CancellationToken);

        Assert.False(capped.Exceeded);
        Assert.Equal(50, sink.Length);
        Assert.Equal(50, capped.BytesRead);
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\Users\x\evil.exe", "evil.exe")]
    [InlineData("spec v3 (final).pdf", "spec v3 (final).pdf")]
    [InlineData("", "file")]
    [InlineData(null, "file")]
    [InlineData("a\r\nb\u0000.txt", "ab.txt")]
    public void INV50_original_name_is_sanitised_for_metadata_only(string? raw, string expected)
        => Assert.Equal(expected, AttachmentName.Sanitize(raw));

    [Fact]
    public void INV50_overlong_names_are_truncated_to_the_column_limit()
        => Assert.Equal(Limits.MaxFileNameLength, AttachmentName.Sanitize(new string('a', 1000)).Length);

    [Fact]
    public void INV50_truncation_never_splits_a_surrogate_pair()
    {
        var name = new string('a', Limits.MaxFileNameLength - 1) + string.Concat(Enumerable.Repeat("😀", 5));

        var result = AttachmentName.Sanitize(name);

        Assert.True(result.Length <= Limits.MaxFileNameLength);
        Assert.False(char.IsHighSurrogate(result[^1]));
    }

    [Fact]
    public void INV50_bidi_override_characters_are_stripped_from_the_display_name()
        => Assert.Equal("evilgpj.exe", AttachmentName.Sanitize("evil\u202Egpj.exe"));

    [Fact]
    public void INV50_storage_key_never_contains_the_file_name()
    {
        var store = new LocalDiskAttachmentStore(Microsoft.Extensions.Options.Options.Create(
            new AttachmentStorageOptions { RootPath = Path.GetTempPath() }));

        var key = store.NewKey(DateTimeOffset.UtcNow);

        Assert.Matches("^[0-9]{4}/[0-9]{2}/[0-9a-f]{32}$", key);
    }
}
