using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatServer.UnitTests;

/// <summary>INV-52: an access check that fails for any reason denies.</summary>
public sealed class FailClosedAccessTests
{
    [Fact]
    public async Task INV52_exception_in_access_check_denies()
    {
        var access = await new ThrowingQuery().GetAccessOrDenyAsync(
            ConversationId.New(), UserId.New(), NullLogger.Instance, CancellationToken.None);

        Assert.Equal(ConversationAccess.Denied, access);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CancellingQuery().GetAccessOrDenyAsync(
            ConversationId.New(), UserId.New(), NullLogger.Instance, cts.Token));
    }

    [Fact]
    public void INV52_default_access_value_is_denied()
        => Assert.Equal(ConversationAccess.Denied, default(ConversationAccess));

    private sealed class ThrowingQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId c, UserId u, CancellationToken ct)
            => throw new InvalidOperationException("database unavailable");
    }

    private sealed class CancellingQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId c, UserId u, CancellationToken ct)
            => Task.FromCanceled<ConversationAccess>(ct);
    }
}
