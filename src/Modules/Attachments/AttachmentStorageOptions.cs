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

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
