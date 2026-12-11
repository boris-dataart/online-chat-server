using System.Net;
using System.Net.Sockets;
using ChatServer.Host.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatServer.UnitTests;

public sealed class TrustedProxyResolverTests
{
    private static readonly IPAddress Proxy = IPAddress.Parse("172.20.0.3");
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TrustedProxyResolver Named(Func<string, CancellationToken, Task<IPAddress[]>> lookup)
        => new("web", _clock, NullLogger.Instance, lookup);

    [Fact]
    public async Task INV28_ipv4_mapped_remote_matches_an_ipv4_proxy()
    {
        // Kestrel listens dual-stack in the container, so the proxy arrives as ::ffff:172.20.0.3.
        var resolver = Named((_, _) => Task.FromResult(new[] { Proxy }));

        Assert.True(await resolver.IsTrustedAsync(Proxy.MapToIPv6(), Ct));
        Assert.False(await resolver.IsTrustedAsync(IPAddress.Parse("198.51.100.9"), Ct));
        Assert.False(await resolver.IsTrustedAsync(null, Ct));
    }

    [Fact]
    public async Task INV28_an_unresolvable_trusted_proxy_trusts_nobody()
    {
        var resolver = Named((_, _) => throw new SocketException((int)SocketError.HostNotFound));

        Assert.False(await resolver.IsTrustedAsync(Proxy, Ct));
        Assert.False(await resolver.IsTrustedAsync(IPAddress.Loopback, Ct));
    }

    [Fact]
    public async Task INV28_dns_answer_is_cached_for_10s_then_refreshed()
    {
        var calls = 0;
        var answer = Proxy;
        var resolver = Named((_, _) =>
        {
            calls++;
            return Task.FromResult(new[] { answer });
        });

        Assert.True(await resolver.IsTrustedAsync(Proxy, Ct));
        _clock.Advance(TimeSpan.FromSeconds(9));
        Assert.True(await resolver.IsTrustedAsync(Proxy, Ct));
        Assert.Equal(1, calls);

        // The proxy container restarted and got a new address.
        answer = IPAddress.Parse("172.20.0.9");
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(await resolver.IsTrustedAsync(Proxy, Ct));
        Assert.True(await resolver.IsTrustedAsync(answer, Ct));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task INV28_concurrent_requests_share_one_lookup()
    {
        var calls = 0;
        var release = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = Named((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return release.Task;
        });

        var requests = Enumerable.Range(0, 20).Select(_ => resolver.IsTrustedAsync(Proxy, Ct).AsTask()).ToArray();
        release.SetResult([Proxy]);

        Assert.All(await Task.WhenAll(requests), Assert.True);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task INV28_a_cancelled_request_does_not_fail_the_lookup_for_the_others()
    {
        var release = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = Named((_, _) => release.Task);
        using var cancelled = new CancellationTokenSource();

        var first = resolver.IsTrustedAsync(Proxy, cancelled.Token).AsTask();
        var second = resolver.IsTrustedAsync(Proxy, Ct).AsTask();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        release.SetResult([Proxy]);
        Assert.True(await second);
    }

    [Fact]
    public void INV28_nearest_hop_is_the_right_most_entry()
    {
        Assert.True(ForwardedHeadersSetup.TryReadNearestHop("6.6.6.6, 203.0.113.42", out var ip));
        Assert.Equal("203.0.113.42", ip!.ToString());
        Assert.False(ForwardedHeadersSetup.TryReadNearestHop("not-an-ip", out _));
        Assert.False(ForwardedHeadersSetup.TryReadNearestHop(default, out _));
    }
}
