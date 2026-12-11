using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace ChatServer.Host.Infrastructure;

/// <summary>
/// INV-24, ADR-0036 (#48): a request under <c>/hubs</c> that carries an <c>Origin</c> header is refused <b>403</b>
/// <c>origin_not_allowed</c> unless that origin is on <c>Hub:AllowedOrigins</c>.
/// </summary>
/// <remarks>
/// The hub authenticates by the <c>SameSite=Lax</c> session cookie (ADR-0005). The browser counts another port or
/// sub-domain of the same host as the same site, so a page there gets the cookie attached to a hub request, and a WebSocket
/// handshake needs no CORS preflight. A browser cannot add a custom header to that handshake (the ADR-0033 defence), but it
/// always sends the page's <c>Origin</c> on it, and on every negotiate and long-polling request from another origin, which
/// the page cannot forge. A request with no <c>Origin</c> therefore comes from the app's own origin or from a non-browser
/// client (the load harness, curl), which cannot borrow anyone's cookie, so it is let through. A cross-site <c>no-cors</c> GET
/// carries no <c>Origin</c> either; it needs a live connection token, which only a POST negotiate issues and a foreign page
/// cannot read (ADR-0038). The guard runs before
/// authentication: a refused request learns nothing about the session and changes nothing.
/// </remarks>
internal static class HubOriginGuard
{
    public const string ErrorCode = "origin_not_allowed";

    public static IServiceCollection AddHubOriginGuard(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<HubOriginOptions>()
            .Bind(configuration.GetSection(HubOriginOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<HubOriginOptions>, HubOriginOptionsValidator>();
        services.AddSingleton(sp => HubOriginPolicy.From(sp.GetRequiredService<IOptions<HubOriginOptions>>().Value));
        return services;
    }

    /// <summary>Must run before authentication, so a refused handshake is never authenticated.</summary>
    public static WebApplication UseHubOriginGuard(this WebApplication app)
    {
        var policy = app.Services.GetRequiredService<HubOriginPolicy>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(HubOriginGuard));

        app.Use(async (context, next) =>
        {
            var origin = context.Request.Headers.Origin;
            if (!Applies(context.Request.Path) || policy.Allows(origin))
            {
                await next();
                return;
            }

            // Debug and bounded: the value is the caller's and the guard runs before any rate limit, so a loop of foreign
            // requests must not fill the log (ADR-0038).
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("Refused a hub request from origin {Origin}.", Describe(origin));
            }

            Error error = new ForbiddenError(ErrorCode, "This origin may not connect to the hub.");
            await error.ToProblem().ExecuteAsync(context);
        });

        return app;
    }

    /// <summary>
    /// True when the first non-empty segment is <c>hubs</c>. Empty segments are skipped, so <c>//hubs/chat</c> (nginx merges
    /// the slashes to pick its location but forwards the URI as sent) is guarded whether or not routing would match it.
    /// </summary>
    internal static bool Applies(PathString path)
    {
        // The first non-empty segment, found on the span: this runs for every request, so it must not allocate.
        var rest = path.Value.AsSpan().TrimStart('/');
        var end = rest.IndexOf('/');
        var first = end < 0 ? rest : rest[..end];
        return first.Equals("hubs", StringComparison.OrdinalIgnoreCase);
    }

    internal const int MaxLoggedOriginLength = 100;

    /// <summary>The origin as it is logged: the header values joined and cut to <see cref="MaxLoggedOriginLength"/> characters.</summary>
    internal static string Describe(StringValues origin)
    {
        var text = origin.ToString();
        return text.Length <= MaxLoggedOriginLength ? text : string.Concat(text.AsSpan(0, MaxLoggedOriginLength), "...");
    }
}

/// <summary>Bound from <c>Hub</c>. The browser origins that may connect to the hub (ADR-0036).</summary>
/// <remarks>
/// appsettings.json ships <c>http://localhost:8081</c> (the web container); appsettings.Development.json repeats it at
/// index 0 and adds <c>http://localhost:5173</c> (the Vite dev server) at index 1, because arrays merge by index. Compose
/// sets <c>Hub__AllowedOrigins__0</c> from <c>HUB_ALLOWED_ORIGIN</c>; a deployment under its own host name sets that to
/// its public origin, and the Vite workflow against the compose Host sets it to <c>http://localhost:5173</c>.
/// </remarks>
internal sealed class HubOriginOptions
{
    public const string SectionName = "Hub";

    /// <summary><c>scheme://host[:port]</c>, http or https, no path, query, fragment, user info or wildcard.</summary>
    public string[] AllowedOrigins { get; set; } = [];
}

internal sealed class HubOriginOptionsValidator : IValidateOptions<HubOriginOptions>
{
    public ValidateOptionsResult Validate(string? name, HubOriginOptions options)
    {
        if (options.AllowedOrigins is not { Length: > 0 })
        {
            return ValidateOptionsResult.Fail("Hub:AllowedOrigins must list at least one origin (for example http://localhost:8081).");
        }

        var failures = options.AllowedOrigins
            .Where(o => !HubOriginPolicy.TryNormalize(o, out _))
            .Select(o => $"Hub:AllowedOrigins entry '{o}' is not an origin: use scheme://host[:port] with http or https, and nothing after it.")
            .ToList();

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>The validated allow-list, normalised to <c>scheme://host:port</c> so case and default ports do not matter.</summary>
internal sealed class HubOriginPolicy
{
    private readonly HashSet<string> _allowed;

    private HubOriginPolicy(HashSet<string> allowed) => _allowed = allowed;

    /// <summary>Options are validated on start, so every entry normalises; an entry that does not is never allowed.</summary>
    public static HubOriginPolicy From(HubOriginOptions options)
        => new([.. options.AllowedOrigins.Select(o => TryNormalize(o, out var n) ? n : null).OfType<string>()]);

    /// <summary>No <c>Origin</c> is allowed; exactly one that is on the list is allowed; anything else is refused.</summary>
    public bool Allows(StringValues origin) => origin.Count switch
    {
        0 => true,
        1 => TryNormalize(origin[0], out var normalized) && _allowed.Contains(normalized),
        _ => false,
    };

    internal static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)
            || value.Contains('*', StringComparison.Ordinal)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || value.EndsWith('?')
            || value.EndsWith('#'))
        {
            return false;
        }

        // IdnHost: browsers serialise Origin in punycode, so a Unicode host in the list must compare in that form.
        normalized = $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port}";
        return true;
    }
}
