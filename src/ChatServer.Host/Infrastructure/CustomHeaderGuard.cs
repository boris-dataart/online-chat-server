using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;

namespace ChatServer.Host.Infrastructure;

/// <summary>
/// INV-24, ADR-0033: a <c>POST</c> to the API that is not JSON must carry <c>X-Requested-With: chat-web</c>.
/// </summary>
/// <remarks>
/// <c>SameSite=Lax</c> treats another port or sub-domain of the same host as the same site, so a page there can submit an
/// HTML form to the API with the session cookie attached. A form can only send <c>application/x-www-form-urlencoded</c>,
/// <c>multipart/form-data</c> or <c>text/plain</c> (or nothing), and it cannot add a header; a script that tries to add one
/// or to send JSON needs a CORS preflight, which the API never grants. FastEndpoints already answers 415 to a non-JSON body
/// on endpoints that take one, so the requests this guard decides are the body-less ones (sign-out, room join and leave,
/// friend-request accept and decline) and the multipart upload. Guarding by content type rather than by a list of routes
/// means a body-less POST added later is protected without anyone remembering to. PUT, PATCH and DELETE cannot come from a
/// form and need a preflight, so they are not touched. The guard runs after authorization, so a request with no session is
/// still answered 401 (as before) and a forged post never reaches a handler.
/// </remarks>
internal static class CustomHeaderGuard
{
    public const string ErrorCode = "custom_header_required";
    public const string HeaderName = "X-Requested-With";
    public const string HeaderValue = "chat-web";

    public static WebApplication UseCustomHeaderGuard(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!NeedsHeader(context.Request) || context.Request.Headers[HeaderName] == HeaderValue)
            {
                await next();
                return;
            }

            Error error = new ValidationError(ErrorCode, $"This request requires the {HeaderName}: {HeaderValue} header.");
            await error.ToProblem().ExecuteAsync(context);
        });

        return app;
    }

    internal static bool NeedsHeader(HttpRequest request)
        => HttpMethods.IsPost(request.Method)
            && request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && !request.HasJsonContentType();
}
