using ChatServer.Modules.Identity.Infrastructure.Authentication;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity.Application;

/// <summary>
/// Mails the reset link when the outbox delivers <see cref="PasswordResetRequested"/> (INV-99). Delivery is at least once,
/// so a retry after a lost acknowledgement can send the link twice; both copies are the same single-use link, which is harmless,
/// so the handler takes no inbox marker.
/// </summary>
internal sealed partial class PasswordResetRequestedHandler(
    IEmailSender email,
    IOptions<EmailOptions> options,
    IdentityDbContext db,
    TimeProvider clock,
    ILogger<PasswordResetRequestedHandler> logger)
    : IIntegrationEventHandler<PasswordResetRequested>
{
    public async Task HandleAsync(PasswordResetRequested integrationEvent, CancellationToken cancellationToken)
    {
        // After a relay outage a retry can run long after the request. A link that is spent (a newer request replaced it, or it was
        // used) or expired can only fail, so it is not sent at all.
        var hash = SessionTokens.Hash(integrationEvent.Token);
        var now = clock.GetUtcNow();
        var live = await db.PasswordResetTokens.AsNoTracking()
            .AnyAsync(t => t.TokenHash == hash && t.UsedAt == null && t.ExpiresAt > now, cancellationToken);
        if (!live)
        {
            LogSkipped(logger, integrationEvent.EventId);
            return;
        }

        var link = ResetLink(options.Value.PublicBaseUrl, integrationEvent.Token);
        var body =
            $"Hello {integrationEvent.Username},\n\n" +
            $"To choose a new password open this link:\n{link}\n\n" +
            $"The link works once and expires in {PasswordResetService.TokenLifetime.TotalHours:0} hour(s). If you did not ask for it, ignore this email: your password stays as it is.";
        await email.SendAsync(new EmailMessage(integrationEvent.Email, "Reset your password", body), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Reset mail {EventId} not sent: its token was replaced, used or has expired")]
    private static partial void LogSkipped(ILogger logger, Guid eventId);

    /// <summary>The absolute link the web client serves (<c>/reset-password?token=…</c>, ADR-0016).</summary>
    public static Uri ResetLink(string publicBaseUrl, string token)
        => new(new Uri(publicBaseUrl.TrimEnd('/') + "/"), $"reset-password?token={Uri.EscapeDataString(token)}");
}
