using System.Net;
using Microsoft.Extensions.Primitives;

namespace ChatServer.Host.Infrastructure;

/// <summary>
/// Takes the client IP from <c>X-Forwarded-For</c>, but only on requests that come from the one configured reverse proxy
/// (the compose <c>web</c> container, ADR-0016), so a session records the browser's IP rather than the proxy's
/// (spec §2.2.4, INV-28). Off unless <c>ForwardedHeaders:TrustedProxy</c> names a host or an IP address.
/// </summary>
/// <remarks>
/// Trust is narrowed to the proxy's own address, not to a network: on Docker Desktop every client that reaches the
/// published API port arrives from a private gateway address, so trusting private ranges would let anyone choose the IP
/// on their session row. Only the nearest hop is read (nginx overwrites the header with the address it saw).
/// </remarks>
internal static class ForwardedHeadersSetup
{
    public const string TrustedProxyKey = "ForwardedHeaders:TrustedProxy";

    /// <summary>Must run before authentication: sign-in reads <c>Connection.RemoteIpAddress</c> for the session row.</summary>
    public static WebApplication UseTrustedProxyHeaders(this WebApplication app)
    {
        var proxy = app.Configuration[TrustedProxyKey];
        if (string.IsNullOrWhiteSpace(proxy))
        {
            return app;
        }

        var resolver = new TrustedProxyResolver(
            proxy.Trim(),
            app.Services.GetRequiredService<TimeProvider>(),
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ForwardedHeadersSetup)));

        app.Use(async (context, next) =>
        {
            var connection = context.Connection;
            if (TryReadNearestHop(context.Request.Headers["X-Forwarded-For"], out var client)
                && await resolver.IsTrustedAsync(connection.RemoteIpAddress, context.RequestAborted))
            {
                connection.RemoteIpAddress = client;
            }

            await next();
        });

        return app;
    }

    /// <summary>The right-most entry of the header: the address the trusted proxy itself saw.</summary>
    internal static bool TryReadNearestHop(StringValues header, out IPAddress? address)
    {
        address = null;
        var last = header.Count == 0 ? null : header[header.Count - 1];
        if (string.IsNullOrWhiteSpace(last))
        {
            return false;
        }

        var hop = last.Split(',')[^1].Trim();
        return IPAddress.TryParse(hop, out address);
    }
}

/// <summary>
/// Resolves the trusted proxy's address, caching DNS answers briefly so a restarted container is followed.
/// Addresses and expiry are one immutable snapshot, and concurrent requests share a single lookup.
/// </summary>
internal sealed class TrustedProxyResolver(string proxy, TimeProvider clock, ILogger logger, Func<string, CancellationToken, Task<IPAddress[]>>? lookup = null)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(10);

    private readonly IPAddress? _literal = IPAddress.TryParse(proxy, out var ip) ? Normalize(ip) : null;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _lookup = lookup ?? ((name, ct) => Dns.GetHostAddressesAsync(name, ct));
    private readonly object _gate = new();
    private Snapshot _snapshot = new([], DateTimeOffset.MinValue);
    private Task<Snapshot>? _refresh;

    private sealed record Snapshot(IPAddress[] Addresses, DateTimeOffset Expires);

    public async ValueTask<bool> IsTrustedAsync(IPAddress? remote, CancellationToken ct)
    {
        if (remote is null)
        {
            return false;
        }

        remote = Normalize(remote);
        if (_literal is not null)
        {
            return _literal.Equals(remote);
        }

        var snapshot = Volatile.Read(ref _snapshot);
        if (clock.GetUtcNow() >= snapshot.Expires)
        {
            // The lookup is not tied to one request's token: a request that goes away must not fail the others.
            snapshot = await StartOrJoinRefresh().WaitAsync(ct);
        }

        return snapshot.Addresses.Contains(remote);
    }

    private Task<Snapshot> StartOrJoinRefresh()
    {
        lock (_gate)
        {
            // A finished lookup is never reused: its answer is what made the snapshot expire-able again.
            if (_refresh is null || _refresh.IsCompleted)
            {
                _refresh = RefreshAsync();
            }

            return _refresh;
        }
    }

    private async Task<Snapshot> RefreshAsync()
    {
        IPAddress[] addresses;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            addresses = [.. (await _lookup(proxy, timeout.Token)).Select(Normalize)];
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or ArgumentException or OperationCanceledException)
        {
            // Fail closed: an unresolvable proxy is trusted by nobody.
            logger.LogWarning(e, "Trusted proxy {Proxy} could not be resolved; X-Forwarded-For is ignored.", proxy);
            addresses = [];
        }

        var snapshot = new Snapshot(addresses, clock.GetUtcNow() + CacheFor);
        Volatile.Write(ref _snapshot, snapshot);
        return snapshot;
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
