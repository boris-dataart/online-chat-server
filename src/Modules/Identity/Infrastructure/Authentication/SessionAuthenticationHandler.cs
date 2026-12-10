using System.Security.Claims;
using System.Text.Encodings.Web;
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
            .Select(s => new { s.Id, s.UserId })
            .SingleOrDefaultAsync(Context.RequestAborted);

        if (session is null)
        {
            return AuthenticateResult.Fail("Session is invalid, revoked or expired.");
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
