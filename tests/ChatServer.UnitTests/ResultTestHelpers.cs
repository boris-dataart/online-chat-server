using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;

namespace ChatServer.UnitTests;

internal static class ResultTestHelpers
{
    public static Fail Failure<T>(this Result<T> result) => result switch
    {
        Fail f => f,
        Ok<T> => throw new InvalidOperationException("Expected a failure but the result was Ok."),
    };

    public static T Success<T>(this Result<T> result) => result switch
    {
        Ok<T> ok => ok.Value,
        Fail f => throw new InvalidOperationException($"Expected Ok but got {f.Error.Code}."),
    };

    public static bool IsKind<TError, T>(this Result<T> result) => result switch
    {
        Fail { Error: var e } => e is TError,
        Ok<T> => false,
    };
}
