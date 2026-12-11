using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Attachments;

/// <summary>
/// Local-disk attachment storage (spec §3.4, ADR-0007). Bound from configuration section
/// <c>Attachments</c> and validated at startup. Limits may be lowered but never raised past the spec.
/// </summary>
public sealed class AttachmentStorageOptions
{
    public const string SectionName = "Attachments";

    /// <summary>Absolute directory; in Docker this is the <c>attachments</c> volume.</summary>
    public string RootPath { get; set; } = string.Empty;

    public long MaxFileBytes { get; set; } = Limits.MaxFileBytes;

    public long MaxImageBytes { get; set; } = Limits.MaxImageBytes;

    /// <summary>A draft not attached to a message within this many hours is deleted (ADR-0031; the spec and ADR-0029 set no retention). Default 24.</summary>
    public int DraftRetentionHours { get; set; } = 24;

    /// <summary>How often the draft sweep runs.</summary>
    public int DraftSweepIntervalMinutes { get; set; } = 15;

    /// <summary>Run the polling loop. Tests that drive the sweep by hand switch it off.</summary>
    public bool DraftSweepEnabled { get; set; } = true;
}

internal sealed class AttachmentStorageOptionsValidator : IValidateOptions<AttachmentStorageOptions>
{
    /// <summary>One year. Beyond it the window is a typo, and a huge value would overflow the cutoff arithmetic.</summary>
    internal const int MaxDraftRetentionHours = 8760;

    /// <summary>One day. A <see cref="PeriodicTimer"/> refuses periods past about 49 days, which would stop the host.</summary>
    internal const int MaxDraftSweepIntervalMinutes = 1440;

    public ValidateOptionsResult Validate(string? name, AttachmentStorageOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.RootPath) || !Path.IsPathFullyQualified(options.RootPath))
        {
            failures.Add($"{AttachmentStorageOptions.SectionName}:RootPath must be an absolute path.");
        }

        if (options.MaxFileBytes is <= 0 or > Limits.MaxFileBytes)
        {
            failures.Add($"{AttachmentStorageOptions.SectionName}:MaxFileBytes must be in 1..{Limits.MaxFileBytes}.");
        }

        if (options.MaxImageBytes is <= 0 or > Limits.MaxImageBytes)
        {
            failures.Add($"{AttachmentStorageOptions.SectionName}:MaxImageBytes must be in 1..{Limits.MaxImageBytes}.");
        }

        if (options.DraftRetentionHours is < 1 or > MaxDraftRetentionHours)
        {
            failures.Add($"{AttachmentStorageOptions.SectionName}:DraftRetentionHours must be in 1..{MaxDraftRetentionHours}.");
        }

        if (options.DraftSweepIntervalMinutes is < 1 or > MaxDraftSweepIntervalMinutes)
        {
            failures.Add($"{AttachmentStorageOptions.SectionName}:DraftSweepIntervalMinutes must be in 1..{MaxDraftSweepIntervalMinutes}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
