using System.Security.Claims;
using System.Text.Encodings.Web;
using ChatServer.Modules.Identity.Domain;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity.Infrastructure.Authentication;

/// <summary>
/// Authenticates a request (HTTP or the SignalR upgrade) by looking up the session cookie's hash
/// in <c>identity.sessions</c>. Revoked or expired sessions fail immediately, which is what makes
/// per-session sign-out effective (INV-24).
/// </summary>
internal sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IdentityDbContext db,
    TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private static readonly TimeSpan LastSeenGranularity = TimeSpan.FromMinutes(5);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(SessionAuthentication.CookieName, out var token) || string.IsNullOrEmpty(token))
        {
            return AuthenticateResult.NoResult();
        }

        var hash = SessionTokens.Hash(token);
        var now = clock.GetUtcNow();
        var session = await db.Sessions
            .AsNoTracking()
            .Where(s => s.TokenHash == hash && s.RevokedAt == null && s.ExpiresAt > now)
            .Select(s => new { s.Id, s.UserId, s.CreatedAt, s.LastSeenAt })
            .SingleOrDefaultAsync(Context.RequestAborted);

        if (session is null)
        {
            return AuthenticateResult.Fail("Session is invalid, revoked or expired.");
        }

        // The first request of a session is always recorded: it is what tells the unused-session sweep (INV-28) that the browser
        // really holds the cookie. After that, a coarse "last active" for the Sessions screen without a write on every request.
        var firstUse = !Session.HasBeenUsed(session.CreatedAt, session.LastSeenAt);
        if (firstUse || now - session.LastSeenAt >= LastSeenGranularity)
        {
            var seenAt = Session.UsedAt(session.CreatedAt, now);
            try
            {
                await db.Sessions.Where(s => s.Id == session.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, seenAt), Context.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "Could not update last_seen_at for session {SessionId}.", session.Id);
            }
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(SessionAuthentication.UserIdClaim, session.UserId.ToString()),
                new Claim(SessionAuthentication.SessionIdClaim, session.Id.ToString()),
            ],
            SessionAuthentication.Scheme);

        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SessionAuthentication.Scheme));
    }
}
