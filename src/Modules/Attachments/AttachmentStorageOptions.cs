using ChatServer.Shared.Primitives;
using ChatServer.Modules.Attachments.Domain;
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

    /// <summary>
    /// The most one user may upload in any rolling <see cref="UploadBudgetWindowMinutes"/> (INV-103, ADR-0043). Not in the
    /// spec: it keeps one account from filling the volume, since uploads are never deleted by age (INV-101).
    /// </summary>
    public long UploadBudgetBytes { get; set; } = DefaultUploadBudgetBytes;

    public int UploadBudgetWindowMinutes { get; set; } = DefaultUploadBudgetWindowMinutes;

    public const long DefaultUploadBudgetBytes = 500L * 1024 * 1024;

    public const int DefaultUploadBudgetWindowMinutes = 60;

    public const int MaxUploadBudgetWindowMinutes = 24 * 60;
}

internal sealed class AttachmentStorageOptionsValidator : IValidateOptions<AttachmentStorageOptions>
{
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

        // A budget smaller than the largest file, or than the least an upload counts for, would refuse it forever.
        if (options.UploadBudgetBytes < Math.Max(Math.Max(options.MaxFileBytes, options.MaxImageBytes), UploadBudget.MinChargeBytes))
        {
            failures.Add(
                $"{AttachmentStorageOptions.SectionName}:UploadBudgetBytes must be at least MaxFileBytes, MaxImageBytes and {UploadBudget.MinChargeBytes}.");
        }

        if (options.UploadBudgetWindowMinutes is < 1 or > AttachmentStorageOptions.MaxUploadBudgetWindowMinutes)
        {
            failures.Add(
                $"{AttachmentStorageOptions.SectionName}:UploadBudgetWindowMinutes must be in 1..{AttachmentStorageOptions.MaxUploadBudgetWindowMinutes}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
