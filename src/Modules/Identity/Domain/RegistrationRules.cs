using System.Net.Mail;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Identity.Domain;

/// <summary>Input rules for registration and password changes. Each returns the cleaned value or a <see cref="ValidationError"/>.</summary>
internal static class RegistrationRules
{
    public static Result<string> Email(string? raw)
    {
        var email = raw?.Trim();
        if (string.IsNullOrEmpty(email) || email.Length > Limits.MaxEmailLength || !IsPlainAddress(email))
        {
            return Invalid<string>("identity.invalid_email", "Enter a valid email address.", "email");
        }

        return Result.Ok(email);
    }

    public static Result<string> Username(string? raw)
    {
        var name = raw?.Trim();
        var valid = name is { Length: >= Limits.MinUsernameLength and <= Limits.MaxUsernameLength }
                    && name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '.' or '-');
        return valid
            ? Result.Ok(name!)
            : Invalid<string>(
                "identity.invalid_username",
                $"Username must be {Limits.MinUsernameLength}-{Limits.MaxUsernameLength} characters: letters, digits, '_', '.' or '-'.",
                "username");
    }

    /// <summary>Passwords are never trimmed.</summary>
    public static Result<string> Password(string? raw, string field = "password")
        => raw is { Length: >= Limits.MinPasswordLength and <= Limits.MaxPasswordLength }
            ? Result.Ok(raw)
            : Invalid<string>(
                "identity.invalid_password",
                $"Password must be {Limits.MinPasswordLength}-{Limits.MaxPasswordLength} characters.",
                field);

    private static bool IsPlainAddress(string email)
        => MailAddress.TryCreate(email, out var parsed) && parsed.Address == email && parsed.Host.Contains('.', StringComparison.Ordinal);

    private static Result<T> Invalid<T>(string code, string message, string field)
        => Result.Fail<T>(new ValidationError(code, message, new Dictionary<string, string[]> { [field] = [message] }));
}
