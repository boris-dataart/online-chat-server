using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity;

public enum EmailProvider
{
    /// <summary>Real delivery through an SMTP relay (production) or Mailpit (development, compose).</summary>
    Smtp,

    /// <summary>Nothing leaves the process: messages are kept in memory for tests and logged. Never the default.</summary>
    Dev,
}

public enum SmtpSecurity
{
    /// <summary>Plain connection upgraded with STARTTLS (port 587). The default.</summary>
    StartTls,

    /// <summary>TLS from the first byte (port 465).</summary>
    Tls,

    /// <summary>No encryption. Only for a local catcher such as Mailpit.</summary>
    None,
}

/// <summary>Configuration section <c>Email</c> (ADR-0028).</summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary><see cref="EmailProvider.Smtp"/> unless a developer or a test says otherwise, so an unconfigured deployment fails at startup instead of silently sending nothing.</summary>
    public EmailProvider Provider { get; set; } = EmailProvider.Smtp;

    /// <summary>Sender address, plain (<c>no-reply@chat.example.com</c>) or with a display name.</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>Public origin of the web client, used to build absolute links in mail (<c>https://chat.example.com</c>).</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    public SmtpOptions Smtp { get; set; } = new();
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;

    /// <summary>Optional: relays that need no login (Mailpit, an internal relay) leave user and password empty.</summary>
    public string User { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    /// <summary>Budget for the whole send (connect, login, transfer). A hung relay must not outlast the outbox claim (<c>Outbox:LockTimeoutSeconds</c>, 60 by default); keep this below it.</summary>
    public int TimeoutSeconds { get; set; } = 20;
}

internal sealed class EmailOptionsValidator(IOptions<ChatServer.Shared.Outbox.OutboxOptions> outbox) : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions o)
    {
        List<string> errors = [];

        if (!Uri.TryCreate(o.PublicBaseUrl, UriKind.Absolute, out var baseUrl) || baseUrl.Scheme is not ("http" or "https"))
        {
            errors.Add("Email:PublicBaseUrl must be an absolute http(s) URL, for example https://chat.example.com. Mail links are built from it.");
        }

        if (!MailAddress.TryCreate(o.From, out _))
        {
            errors.Add("Email:From must be an email address, for example no-reply@chat.example.com.");
        }

        if (o.Provider == EmailProvider.Smtp)
        {
            if (string.IsNullOrWhiteSpace(o.Smtp.Host))
            {
                errors.Add("Email:Smtp:Host is required. Set it to your SMTP relay (docker compose uses the bundled Mailpit), or set Email:Provider to Dev for a development run that sends nothing.");
            }

            if (o.Smtp.Port is < 1 or > 65535)
            {
                errors.Add("Email:Smtp:Port must be 1 to 65535.");
            }

            var claim = outbox.Value.LockTimeoutSeconds;
            if (o.Smtp.TimeoutSeconds < 1 || o.Smtp.TimeoutSeconds >= claim)
            {
                errors.Add($"Email:Smtp:TimeoutSeconds must be 1 to {claim - 1}, below Outbox:LockTimeoutSeconds ({claim}), or a slow relay would be retried while still sending.");
            }

            if (string.IsNullOrEmpty(o.Smtp.User) != string.IsNullOrEmpty(o.Smtp.Password))
            {
                errors.Add("Email:Smtp:User and Email:Smtp:Password are set together or not at all.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
