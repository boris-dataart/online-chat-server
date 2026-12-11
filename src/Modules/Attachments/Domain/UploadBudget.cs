namespace ChatServer.Modules.Attachments.Domain;

/// <summary>
/// The per-user upload budget (INV-102, ADR-0038): the bytes a user uploads in any rolling window are limited. An upload
/// counts as at least one file-system block, the space even an empty file takes, so a flood of tiny files is limited too.
/// </summary>
internal static class UploadBudget
{
    /// <summary>The least an upload counts for: one 4 KiB block.</summary>
    public const long MinChargeBytes = 4096;

    /// <summary>
    /// What a request's body holds besides the file, for the requests the web client and common HTTP libraries send: an
    /// optional comment part (up to 1 024 characters, at most 3 UTF-8 bytes each) and one file part whose name is within
    /// 255 characters, with boundaries and part headers. A client that adds other parts or longer headers may be refused
    /// up to those extra bytes early; the exact check after the body is stored decides every other case.
    /// </summary>
    public const long MultipartAllowanceBytes = 8 * 1024;

    public static long Charge(long sizeBytes) => Math.Max(sizeBytes, MinChargeBytes);

    /// <summary>
    /// A lower bound for the file in a request, from its <c>Content-Length</c> less <see cref="MultipartAllowanceBytes"/>,
    /// within [<see cref="MinChargeBytes"/>, <paramref name="largestUpload"/>]. With no length, the smallest charge.
    /// </summary>
    public static long DeclaredCharge(long? requestLength, long largestUpload)
        => requestLength is { } length
            ? Math.Clamp(length - MultipartAllowanceBytes, MinChargeBytes, Math.Max(largestUpload, MinChargeBytes))
            : MinChargeBytes;

    /// <summary>Whole seconds until <paramref name="freesAt"/>, at least 1, as <c>Retry-After</c> wants.</summary>
    public static int RetryAfterSeconds(DateTimeOffset freesAt, DateTimeOffset now)
        => (int)Math.Max(1, Math.Ceiling((freesAt - now).TotalSeconds));
}
