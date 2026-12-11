namespace ChatServer.Shared.Errors;

/// <summary>Input failed validation (HTTP 400).</summary>
public sealed record ValidationError(string Code, string Message, IReadOnlyDictionary<string, string[]>? Fields = null);

/// <summary>Caller is not authenticated or their session is no longer valid (HTTP 401).</summary>
public sealed record UnauthorizedError(string Code, string Message);

/// <summary>
/// Caller is authenticated but may not perform the action (HTTP 403).
/// For resources whose existence must not leak (attachments, private rooms) use <see cref="NotFoundError"/> instead.
/// </summary>
public sealed record ForbiddenError(string Code, string Message);

/// <summary>Resource does not exist or is not visible to the caller (HTTP 404).</summary>
public sealed record NotFoundError(string Code, string Message);

/// <summary>Action conflicts with current state, e.g. duplicate username or owner leaving own room (HTTP 409).</summary>
public sealed record ConflictError(string Code, string Message);

/// <summary>Request entity exceeds a configured limit, e.g. 3 KB text / 3 MB image / 20 MB file (HTTP 413).</summary>
public sealed record TooLargeError(string Code, string Message, long LimitBytes);

/// <summary>
/// Caller exceeded a request-rate limit (HTTP 429). <paramref name="RetryAfterSeconds"/> is whole seconds, at least 1,
/// sent as the <c>Retry-After</c> header and as <c>retryAfterSeconds</c> in the problem body.
/// </summary>
public sealed record RateLimitedError(string Code, string Message, int RetryAfterSeconds);

/// <summary>Unexpected failure that was nevertheless captured as a value (HTTP 500).</summary>
public sealed record UnexpectedError(string Code, string Message);

/// <summary>
/// Closed set of expected failure kinds. Every <c>switch</c> over <see cref="Error"/> must be exhaustive
/// (CS8509 is a build error), so adding a case forces every mapping to be revisited.
/// </summary>
public union Error(
    ValidationError,
    UnauthorizedError,
    ForbiddenError,
    NotFoundError,
    ConflictError,
    TooLargeError,
    RateLimitedError,
    UnexpectedError)
{
    public string Code => this switch
    {
        ValidationError e => e.Code,
        UnauthorizedError e => e.Code,
        ForbiddenError e => e.Code,
        NotFoundError e => e.Code,
        ConflictError e => e.Code,
        TooLargeError e => e.Code,
        RateLimitedError e => e.Code,
        UnexpectedError e => e.Code,
    };

    public string Message => this switch
    {
        ValidationError e => e.Message,
        UnauthorizedError e => e.Message,
        ForbiddenError e => e.Message,
        NotFoundError e => e.Message,
        ConflictError e => e.Message,
        TooLargeError e => e.Message,
        RateLimitedError e => e.Message,
        UnexpectedError e => e.Message,
    };
}
