namespace ChatServer.Host.Infrastructure.RateLimiting;

/// <summary>Endpoint groups that have their own per-IP budget (ADR-0026).</summary>
public enum AuthEndpointGroup
{
    SignIn,
    Register,
    PasswordReset,
    PasswordChange,
    AccountDelete,
}

/// <summary>Maps a request to its <see cref="AuthEndpointGroup"/>. The routes are those of the Identity module's endpoints.</summary>
internal static class AuthEndpoints
{
    public static AuthEndpointGroup? Match(string method, string path)
    {
        var route = path.Length > 1 ? path.TrimEnd('/') : path;
        var isPost = HttpMethods.IsPost(method);

        if (isPost)
        {
            if (Is(route, "/api/identity/sign-in"))
            {
                return AuthEndpointGroup.SignIn;
            }

            if (Is(route, "/api/identity/register"))
            {
                return AuthEndpointGroup.Register;
            }

            if (Is(route, "/api/identity/password-reset/request") || Is(route, "/api/identity/password-reset/confirm"))
            {
                return AuthEndpointGroup.PasswordReset;
            }

            if (Is(route, "/api/identity/password/change"))
            {
                return AuthEndpointGroup.PasswordChange;
            }
        }
        else if (HttpMethods.IsDelete(method) && Is(route, "/api/identity/account"))
        {
            return AuthEndpointGroup.AccountDelete;
        }

        return null;
    }

    private static bool Is(string route, string expected) => string.Equals(route, expected, StringComparison.OrdinalIgnoreCase);
}
