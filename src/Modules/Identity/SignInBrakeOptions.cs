using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity;

/// <summary>
/// Bound from configuration section <c>SignInBrake</c> (ADR-0039, INV-102): the per-account back-off on sign-in attempts. The
/// first <see cref="FreeFailures"/> attempts in a window are not delayed; each further one has to wait twice as long as the
/// one before, up to <see cref="MaxDelaySeconds"/>. It is a brake, not a hard lockout: each wait is bounded and a password reset clears it. An attacker who guesses at every expiry can still keep the owner out until a reset.
/// </summary>
public sealed class SignInBrakeOptions
{
    public const string SectionName = "SignInBrake";

    public const int MaxFreeFailures = 100;
    public const int MaxDelayCeilingSeconds = 3600;
    public const int MaxWindowCeilingSeconds = 86_400;
    public const int MinTrackedAccounts = 100;
    public const int MaxTrackedAccountsCeiling = 100_000;

    /// <summary>Off only where a test or harness signs in with wrong passwords on purpose.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Failed attempts against one account that are answered at full speed. The next one starts the back-off. Default 5.</summary>
    public int FreeFailures { get; set; } = 5;

    /// <summary>The wait after the first attempt that starts the back-off; it doubles with every further attempt. Default 2 s.</summary>
    public int BaseDelaySeconds { get; set; } = 2;

    /// <summary>The longest wait for any one refusal (it caps each wait, not the owner's total time out). Default 300 s.</summary>
    public int MaxDelaySeconds { get; set; } = 300;

    /// <summary>An account's failures are forgotten once no attempt was made for this long. At least <see cref="MaxDelaySeconds"/>. Default 900 s.</summary>
    public int WindowSeconds { get; set; } = 900;

    /// <summary>Accounts (registered or not) tracked at once; the least recently attempted is dropped past it. Default 10,000. A key is up to 320 characters, so about 850 bytes each: 8.5 MB at the default, 85 MB at the ceiling.</summary>
    public int MaxTrackedAccounts { get; set; } = 10_000;
}

internal sealed class SignInBrakeOptionsValidator : IValidateOptions<SignInBrakeOptions>
{
    public ValidateOptionsResult Validate(string? name, SignInBrakeOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (options.FreeFailures is < 1 or > SignInBrakeOptions.MaxFreeFailures)
        {
            failures.Add($"SignInBrake:FreeFailures must be in 1..{SignInBrakeOptions.MaxFreeFailures}.");
        }

        if (options.BaseDelaySeconds is < 1 or > SignInBrakeOptions.MaxDelayCeilingSeconds)
        {
            failures.Add($"SignInBrake:BaseDelaySeconds must be in 1..{SignInBrakeOptions.MaxDelayCeilingSeconds}.");
        }

        if (options.MaxDelaySeconds < options.BaseDelaySeconds || options.MaxDelaySeconds > SignInBrakeOptions.MaxDelayCeilingSeconds)
        {
            failures.Add($"SignInBrake:MaxDelaySeconds must be in BaseDelaySeconds..{SignInBrakeOptions.MaxDelayCeilingSeconds}.");
        }

        if (options.WindowSeconds < options.MaxDelaySeconds || options.WindowSeconds > SignInBrakeOptions.MaxWindowCeilingSeconds)
        {
            failures.Add($"SignInBrake:WindowSeconds must be in MaxDelaySeconds..{SignInBrakeOptions.MaxWindowCeilingSeconds}, so a wait never outlives the memory of the failures behind it.");
        }

        if (options.MaxTrackedAccounts is < SignInBrakeOptions.MinTrackedAccounts or > SignInBrakeOptions.MaxTrackedAccountsCeiling)
        {
            failures.Add($"SignInBrake:MaxTrackedAccounts must be in {SignInBrakeOptions.MinTrackedAccounts}..{SignInBrakeOptions.MaxTrackedAccountsCeiling}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
