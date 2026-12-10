using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Identity.Application;

internal static class ResultPatterns
{
    /// <summary>Unwraps a success or hands back the error, so use cases can early-return without nested switches.</summary>
    public static bool TryOk<T>(this Result<T> result, out T value, out Error error)
    {
        if (result is Ok<T> ok)
        {
            value = ok.Value;
            error = default;
            return true;
        }

        value = default!;
        error = result is Fail fail ? fail.Error : throw new InvalidOperationException("Result was neither Ok nor Fail.");
        return false;
    }
}
