using System.Net;
using System.Net.Sockets;

namespace ChatServer.Host.Infrastructure.RateLimiting;

/// <summary>The outcome of one <see cref="AuthRateLimiter.TryAcquire"/> call.</summary>
/// <param name="IsFirstDenial">True for the first refusal of a client in a window, so a flood is logged once per client.</param>
internal readonly record struct RateLimitDecision(bool IsPermitted, int RetryAfterSeconds, bool IsFirstDenial = false);

/// <summary>
/// Fixed-window counter per (endpoint group, client IP). Written against <see cref="TimeProvider"/> because the built-in
/// ASP.NET Core limiters time themselves with the system clock, so a test could not move their window (ADR-0026).
/// </summary>
/// <remarks>
/// One lock guards everything: only a handful of authentication requests a second reach it, and holding it keeps the
/// count, the window and the sweep consistent. A window opens at a client's first request and lasts
/// <see cref="RateLimitingOptions.WindowSeconds"/>; expired entries are dropped once per window so memory follows the
/// request rate, not the number of addresses ever seen.
/// </remarks>
internal sealed class AuthRateLimiter(RateLimitingOptions options, TimeProvider clock)
{
    private const string UnknownClient = "unknown";

    private readonly TimeSpan _window = TimeSpan.FromSeconds(options.WindowSeconds);
    private readonly Lock _gate = new();
    private readonly Dictionary<(AuthEndpointGroup Group, string Client, string Subject), Window> _windows = [];
    private DateTimeOffset _nextSweep = DateTimeOffset.MinValue;

    private sealed class Window(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;

        public int Count { get; set; }

        public bool Denied { get; set; }
    }

    /// <summary>Clients with an open window (for tests).</summary>
    public int TrackedClients
    {
        get
        {
            lock (_gate)
            {
                return _windows.Count;
            }
        }
    }

    /// <param name="subject">
    /// Narrows the budget to one caller behind the address (a hash of the session cookie, for the endpoints that need a
    /// session), so anonymous requests from a shared address cannot spend a signed-in user's budget. Null: the address alone.
    /// </param>
    public RateLimitDecision TryAcquire(AuthEndpointGroup group, IPAddress? client, string? subject = null)
    {
        var key = (group, ClientKey(client), subject ?? string.Empty);
        var limit = options.LimitFor(group);

        lock (_gate)
        {
            var now = clock.GetUtcNow();
            Sweep(now);

            // A clock stepped backwards (now < Start) opens a new window instead of stretching the old one.
            if (!_windows.TryGetValue(key, out var window) || now < window.Start || now >= window.Start + _window)
            {
                window = new Window(now);
                _windows[key] = window;
            }

            if (window.Count < limit)
            {
                window.Count++;
                return new RateLimitDecision(true, 0);
            }

            var remaining = window.Start + _window - now;
            var first = !window.Denied;
            window.Denied = true;
            return new RateLimitDecision(false, Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds)), first);
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        if (now < _nextSweep && _nextSweep <= now + _window)
        {
            return;
        }

        foreach (var (key, window) in _windows)
        {
            if (now < window.Start || now >= window.Start + _window)
            {
                _windows.Remove(key);
            }
        }

        _nextSweep = now + _window;
    }

    /// <summary>IPv4-mapped addresses count as IPv4; IPv6 clients are keyed on their /64, which one subscriber controls.</summary>
    private static string ClientKey(IPAddress? address)
    {
        if (address is null)
        {
            return UnknownClient;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }
}
