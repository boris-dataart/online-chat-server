using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Shared.Http;

/// <summary>
/// The one place that maps <see cref="Error"/> cases to HTTP (RFC 9457 ProblemDetails).
/// Lives in Shared so every module's endpoints map errors identically (ADR-0003).
/// </summary>
public static class ResultHttpExtensions
{
    public static int ToStatusCode(this Error error) => error switch
    {
        ValidationError => StatusCodes.Status400BadRequest,
        UnauthorizedError => StatusCodes.Status401Unauthorized,
        ForbiddenError => StatusCodes.Status403Forbidden,
        NotFoundError => StatusCodes.Status404NotFound,
        ConflictError => StatusCodes.Status409Conflict,
        TooLargeError => StatusCodes.Status413PayloadTooLarge,
        RateLimitedError => StatusCodes.Status429TooManyRequests,
        UnexpectedError => StatusCodes.Status500InternalServerError,
    };

    public static IResult ToProblem(this Error error)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = error.Code };
        return error switch
        {
            ValidationError v => TypedResults.ValidationProblem(
                v.Fields ?? new Dictionary<string, string[]>(),
                detail: v.Message,
                extensions: extensions),
            TooLargeError t => TypedResults.Problem(
                detail: t.Message,
                statusCode: error.ToStatusCode(),
                extensions: new Dictionary<string, object?>(extensions) { ["limitBytes"] = t.LimitBytes }),
            RateLimitedError r => new WithRetryAfter(
                r.RetryAfterSeconds,
                TypedResults.Problem(
                    detail: r.Message,
                    statusCode: error.ToStatusCode(),
                    extensions: new Dictionary<string, object?>(extensions) { ["retryAfterSeconds"] = r.RetryAfterSeconds })),
            UnauthorizedError or ForbiddenError or NotFoundError or ConflictError or UnexpectedError =>
                TypedResults.Problem(detail: error.Message, statusCode: error.ToStatusCode(), extensions: extensions),
        };
    }

    public static IResult ToHttpResult<T>(this Result<T> result, Func<T, IResult> onOk) => result switch
    {
        Ok<T> ok => onOk(ok.Value),
        Fail fail => fail.Error.ToProblem(),
    };

    /// <summary>Sets <c>Retry-After</c> (RFC 9110 §10.2.3, delay-seconds) and then runs the wrapped result.</summary>
    private sealed class WithRetryAfter(int seconds, IResult inner) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return inner.ExecuteAsync(httpContext);
        }
    }
}
