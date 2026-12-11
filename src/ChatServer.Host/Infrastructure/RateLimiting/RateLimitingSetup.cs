using ChatServer.Modules.Identity;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace ChatServer.Host.Infrastructure.RateLimiting;

internal static class RateLimitingSetup
{
    public const string ErrorCode = "rate_limited";

    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(configuration.GetSection(RateLimitingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RateLimitingOptions>, RateLimitingOptionsValidator>();
        services.AddSingleton(sp => new AuthRateLimiter(
            sp.GetRequiredService<IOptions<RateLimitingOptions>>().Value,
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }

    /// <summary>
    /// Must run after <see cref="ForwardedHeadersSetup.UseTrustedProxyHeaders"/> (the client IP) and before authentication,
    /// so a flood of unauthenticated requests is refused before any password is hashed.
    /// </summary>
    public static WebApplication UseAuthRateLimiting(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Enabled)
        {
            return app;
        }

        var limiter = app.Services.GetRequiredService<AuthRateLimiter>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RateLimitingSetup));

        app.Use(async (context, next) =>
        {
            if (AuthEndpoints.Match(context.Request.Method, context.Request.Path.Value ?? string.Empty) is not { } group)
            {
                await next();
                return;
            }

            var decision = limiter.TryAcquire(group, context.Connection.RemoteIpAddress, SubjectFor(group, context));
            if (decision.IsPermitted)
            {
                await next();
                return;
            }

            if (decision.IsFirstDenial)
            {
                logger.LogWarning(
                    "Rate limit reached for {Group} from {Client}; refusing until the window ends in {Seconds} s.",
                    group, context.Connection.RemoteIpAddress, decision.RetryAfterSeconds);
            }

            Error error = new RateLimitedError(
                ErrorCode,
                $"Too many attempts. Try again in {decision.RetryAfterSeconds} s.",
                decision.RetryAfterSeconds);
            await error.ToProblem().ExecuteAsync(context);
        });

        return app;
    }

    /// <summary>
    /// Password change and account delete need a session. Their budget is per session cookie (hashed, never stored raw), so
    /// anonymous requests from a shared address spend only the address's own bucket, not a signed-in user's. A made-up cookie
    /// only opens a bucket of its own: the request is refused 401 without hashing a password.
    /// </summary>
    private static string? SubjectFor(AuthEndpointGroup group, HttpContext context)
    {
        if (group is not (AuthEndpointGroup.PasswordChange or AuthEndpointGroup.AccountDelete)
            || !context.Request.Cookies.TryGetValue(SessionAuthentication.CookieName, out var token)
            || string.IsNullOrEmpty(token))
        {
            return null;
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)), 0, 8);
    }
}
