using ChatServer.Modules.Identity.Application;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

/// <summary>The <c>chat_session</c> cookie: HttpOnly, Secure, SameSite=Lax (ADR-0005).</summary>
internal static class SessionCookies
{
    public static void Set(HttpContext context, SignedIn signedIn)
        => context.Response.Cookies.Append(SessionAuthentication.CookieName, signedIn.Token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            // Persistent ("Keep me signed in") survives browser close; otherwise a browser-session cookie.
            Expires = signedIn.IsPersistent ? signedIn.ExpiresAt : null,
            IsEssential = true,
        });

    public static void Clear(HttpContext context)
        => context.Response.Cookies.Delete(SessionAuthentication.CookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
        });
}
