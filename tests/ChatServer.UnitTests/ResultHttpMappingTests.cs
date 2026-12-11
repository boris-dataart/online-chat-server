using System.Text.Json;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using ChatServer.Shared.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.UnitTests;

/// <summary>Contract: every <see cref="Error"/> case maps to one HTTP status and a ProblemDetails body with its code.</summary>
public sealed class ResultHttpMappingTests
{
    public static TheoryData<Error, int> Cases => new()
    {
        { new ValidationError("v", "bad"), 400 },
        { new UnauthorizedError("u", "who"), 401 },
        { new ForbiddenError("f", "no"), 403 },
        { new NotFoundError("n", "gone"), 404 },
        { new ConflictError("c", "clash"), 409 },
        { new TooLargeError("t", "big", 3072), 413 },
        { new RateLimitedError("r", "slow down", 7), 429 },
        { new UnexpectedError("x", "oops"), 500 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Error_maps_to_problem_details(Error error, int expectedStatus)
    {
        Assert.Equal(expectedStatus, error.ToStatusCode());

        var (status, body) = await ExecuteAsync(Result.Fail<int>(error).ToHttpResult(TypedResults.Ok));

        Assert.Equal(expectedStatus, status);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(expectedStatus, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(error.Code, json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task INV98_rate_limited_error_sets_retry_after_header_and_body()
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        using var stream = new MemoryStream();
        context.Response.Body = stream;

        Error error = new RateLimitedError("rate.limited", "Too many attempts.", 7);
        await error.ToProblem().ExecuteAsync(context);

        Assert.Equal(429, context.Response.StatusCode);
        Assert.Equal("7", context.Response.Headers.RetryAfter.ToString());
        using var json = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(7, json.RootElement.GetProperty("retryAfterSeconds").GetInt32());
        Assert.Equal("rate.limited", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Ok_maps_through_success_callback()
    {
        var (status, body) = await ExecuteAsync(Result.Ok(7).ToHttpResult(v => TypedResults.Ok(new { v })));

        Assert.Equal(200, status);
        Assert.Contains("7", body, StringComparison.Ordinal);
    }

    private static async Task<(int Status, string Body)> ExecuteAsync(IResult result)
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        using var stream = new MemoryStream();
        context.Response.Body = stream;

        await result.ExecuteAsync(context);

        return (context.Response.StatusCode, System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }
}
