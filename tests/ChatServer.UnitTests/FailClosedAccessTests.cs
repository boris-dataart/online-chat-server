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
    public async Task INV52_GetGrantOrDenyAsync_denies_when_the_query_throws()
    {
        var grant = await new ThrowingQuery().GetGrantOrDenyAsync(
            ConversationId.New(), UserId.New(), NullLogger.Instance, CancellationToken.None);

        Assert.Equal(ConversationAccess.Denied, grant.Access);
        Assert.Null(grant.MembershipVersion);
    }

    [Fact]
    public async Task INV52_GetGrantOrDenyAsync_rethrows_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CancellingQuery().GetGrantOrDenyAsync(
            ConversationId.New(), UserId.New(), NullLogger.Instance, cts.Token));
    }

    [Fact]
    public void INV52_the_zero_grant_is_denied_without_a_version()
    {
        Assert.Equal(ConversationAccess.Denied, default(ConversationGrant).Access);
        Assert.Equal(ConversationAccess.Denied, ConversationGrant.Denied.Access);
    }

    [Fact]
    public async Task INV52_a_query_that_only_knows_access_grants_it_with_no_version()
    {
        var grant = await ((IConversationAccessQuery)new ReadOnlyQuery()).GetGrantAsync(ConversationId.New(), UserId.New(), CancellationToken.None);

        Assert.Equal(new ConversationGrant(ConversationAccess.ReadOnly, null), grant);
    }

    [Fact]
    public void INV52_default_access_value_is_denied()
        => Assert.Equal(ConversationAccess.Denied, default(ConversationAccess));

    private sealed class ThrowingQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId c, UserId u, CancellationToken ct)
            => throw new InvalidOperationException("database unavailable");
    }

    private sealed class ReadOnlyQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId c, UserId u, CancellationToken ct)
            => Task.FromResult(ConversationAccess.ReadOnly);
    }

    private sealed class CancellingQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId c, UserId u, CancellationToken ct)
            => Task.FromCanceled<ConversationAccess>(ct);
    }
}
