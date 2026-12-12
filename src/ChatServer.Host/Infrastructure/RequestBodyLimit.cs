using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;

namespace ChatServer.Host.Infrastructure;

/// <summary>
/// INV-13: every request body is capped at <see cref="Limits.MaxJsonRequestBytes"/> unless its endpoint says otherwise.
/// </summary>
/// <remarks>
/// Kestrel's own limit is the hard ceiling, <see cref="Limits.MaxUploadRequestBytes"/>, because the upload endpoint needs it.
/// Routing runs first and has already applied an endpoint's own <c>RequestSizeLimitAttribute</c> metadata (the upload raises
/// the limit to the ceiling, the message endpoints lower it to 32 KB), so this middleware leaves those alone and lowers the
/// limit of every other request, matched or not, before anything reads the body. Without it, any endpoint, including the
/// anonymous sign-in and register, would parse a 21 MB JSON body.
/// </remarks>
internal static class RequestBodyLimit
{
    public static WebApplication UseRequestBodyLimit(this WebApplication app)
    {
        app.Use((context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is null
                && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            {
                body.MaxRequestBodySize = Limits.MaxJsonRequestBytes;
            }

            return next(context);
        });

        return app;
    }
}
