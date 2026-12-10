using ChatServer.Shared.Errors;

namespace ChatServer.Shared.Results;

/// <summary>Success case of <see cref="Result{T}"/>.</summary>
public sealed record Ok<T>(T Value);

/// <summary>Failure case of <see cref="Result{T}"/>.</summary>
public sealed record Fail(Error Error);

/// <summary>
/// Railway-oriented result: exactly one of <see cref="Ok{T}"/> or <see cref="Fail"/>.
/// Consume it with an exhaustive <c>switch</c> or the combinators in <see cref="ResultExtensions"/>.
/// </summary>
public union Result<T>(Ok<T>, Fail)
{
    public bool IsSuccess => this is Ok<T>;

    public bool IsFailure => !IsSuccess;
}

/// <summary>Factory helpers so call sites read <c>Result.Ok(x)</c> / <c>Result.Fail&lt;T&gt;(error)</c>.</summary>
public static class Result
{
    public static Result<T> Ok<T>(T value) => new Ok<T>(value);

    public static Result<Unit> Ok() => new Ok<Unit>(Unit.Value);

    public static Result<T> Fail<T>(Error error) => new Fail(error);

    /// <summary>Wraps a nullable lookup: <c>null</c> becomes <paramref name="whenNull"/>.</summary>
    public static Result<T> FromNullable<T>(T? value, Error whenNull)
        where T : class
        => value is null ? new Fail(whenNull) : new Ok<T>(value);
}

/// <summary>Value for results that carry no payload.</summary>
public readonly record struct Unit
{
    public static readonly Unit Value;
}
