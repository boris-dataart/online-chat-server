using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;

namespace ChatServer.UnitTests;

public sealed class ResultTests
{
    private static readonly Error Boom = new ConflictError("boom", "Boom.");

    [Fact]
    public void Ok_is_success_and_carries_value()
    {
        var result = Result.Ok(42);

        Assert.True(result.IsSuccess);
        Assert.Equal(42, Assert.IsType<Ok<int>>(result.Value).Value);
    }

    [Fact]
    public void Fail_is_failure_and_carries_error()
    {
        var result = Result.Fail<int>(Boom);

        Assert.True(result.IsFailure);
        Assert.Equal(Boom, Assert.IsType<Fail>(result.Value).Error);
    }

    [Fact]
    public void Map_and_Bind_run_on_success_track()
    {
        var result = Result.Ok(2)
            .Map(x => x * 10)
            .Bind(x => Result.Ok($"v{x}"));

        Assert.Equal("v20", result.Match(v => v, e => e.Code));
    }

    [Fact]
    public void Failure_short_circuits_every_later_step()
    {
        var calls = 0;
        var result = Result.Fail<int>(Boom)
            .Map(x => { calls++; return x + 1; })
            .Bind(x => { calls++; return Result.Ok(x); })
            .Tap(_ => calls++);

        Assert.Equal(0, calls);
        Assert.Equal("boom", result.Match(_ => "ok", e => e.Code));
    }

    [Fact]
    public void Ensure_switches_to_failure_when_predicate_fails()
    {
        var tooLong = new TooLargeError("message.too_large", "Too large.", 3072);

        var result = Result.Ok(new string('a', 4000)).Ensure(s => s.Length <= 3072, tooLong);

        Assert.Equal(tooLong, Assert.IsType<Fail>(result.Value).Error);
    }

    [Fact]
    public async Task BindAsync_chains_on_tasks()
    {
        var result = await Task.FromResult(Result.Ok(1))
            .BindAsync(x => Task.FromResult(Result.Ok(x + 1)))
            .MapAsync(x => x * 3);

        Assert.Equal(6, result.Match(v => v, _ => -1));
    }

    [Fact]
    public void FromNullable_maps_null_to_error()
    {
        var notFound = new NotFoundError("user.not_found", "No such user.");

        Assert.True(Result.FromNullable<string>(null, notFound).IsFailure);
        Assert.True(Result.FromNullable("x", notFound).IsSuccess);
    }

    [Fact]
    public void Error_exposes_code_and_message_for_every_case()
    {
        Error[] all =
        [
            new ValidationError("v", "V"),
            new UnauthorizedError("u", "U"),
            new ForbiddenError("f", "F"),
            new NotFoundError("n", "N"),
            new ConflictError("c", "C"),
            new TooLargeError("t", "T", 1),
            new RateLimitedError("r", "R", 5),
            new UnexpectedError("x", "X"),
        ];

        Assert.Equal(["v", "u", "f", "n", "c", "t", "r", "x"], all.Select(e => e.Code));
        Assert.Equal(["V", "U", "F", "N", "C", "T", "R", "X"], all.Select(e => e.Message));
    }
}
