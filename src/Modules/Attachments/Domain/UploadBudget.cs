namespace ChatServer.Modules.Attachments.Domain;

/// <summary>
/// The per-user upload budget (INV-102, ADR-0038): the bytes a user uploads in any rolling window are limited. An upload
/// counts as at least one file-system block, the space even an empty file takes, so a flood of tiny files is limited too.
/// </summary>
internal static class UploadBudget
{
    /// <summary>The least an upload counts for: one 4 KiB block.</summary>
    public const long MinChargeBytes = 4096;

    public static long Charge(long sizeBytes) => Math.Max(sizeBytes, MinChargeBytes);

    /// <summary>Whole seconds until <paramref name="freesAt"/>, at least 1, as <c>Retry-After</c> wants.</summary>
    public static int RetryAfterSeconds(DateTimeOffset freesAt, DateTimeOffset now)
        => (int)Math.Max(1, Math.Ceiling((freesAt - now).TotalSeconds));
}
