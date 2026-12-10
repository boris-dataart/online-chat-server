using ChatServer.Shared.Errors;

namespace ChatServer.Shared.Results;

/// <summary>
/// Railway combinators. Each one is an exhaustive switch over the union, so the compiler
/// guarantees both tracks are handled.
/// </summary>
public static class ResultExtensions
{
    public static Result<TOut> Map<TIn, TOut>(this Result<TIn> result, Func<TIn, TOut> map) => result switch
    {
        Ok<TIn> ok => new Ok<TOut>(map(ok.Value)),
        Fail fail => fail,
    };

    public static Result<TOut> Bind<TIn, TOut>(this Result<TIn> result, Func<TIn, Result<TOut>> bind) => result switch
    {
        Ok<TIn> ok => bind(ok.Value),
        Fail fail => fail,
    };

    public static async Task<Result<TOut>> BindAsync<TIn, TOut>(
        this Result<TIn> result, Func<TIn, Task<Result<TOut>>> bind) => result switch
    {
        Ok<TIn> ok => await bind(ok.Value),
        Fail fail => fail,
    };

    public static async Task<Result<TOut>> BindAsync<TIn, TOut>(
        this Task<Result<TIn>> result, Func<TIn, Task<Result<TOut>>> bind)
        => await (await result).BindAsync(bind);

    public static async Task<Result<TOut>> MapAsync<TIn, TOut>(
        this Task<Result<TIn>> result, Func<TIn, TOut> map)
        => (await result).Map(map);

    /// <summary>Stays on the success track only if <paramref name="predicate"/> holds.</summary>
    public static Result<T> Ensure<T>(this Result<T> result, Func<T, bool> predicate, Error error) => result switch
    {
        Ok<T> ok => predicate(ok.Value) ? ok : new Fail(error),
        Fail fail => fail,
    };

    /// <summary>Runs a side effect on success and passes the result through unchanged.</summary>
    public static Result<T> Tap<T>(this Result<T> result, Action<T> action)
    {
        if (result is Ok<T> ok)
        {
            action(ok.Value);
        }

        return result;
    }

    public static TOut Match<T, TOut>(this Result<T> result, Func<T, TOut> onOk, Func<Error, TOut> onFail) => result switch
    {
        Ok<T> ok => onOk(ok.Value),
        Fail fail => onFail(fail.Error),
    };
}
