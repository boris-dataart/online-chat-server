using System.Collections.Concurrent;

namespace ChatServer.Host.Realtime;

/// <summary>
/// Tracks which open hub connections belong to which session so a revoked session's connections can be closed
/// at once (INV-24). Authentication only runs when a connection is established; without this, a revoked or
/// deleted account's open tab would keep receiving pushes.
/// </summary>
internal sealed class HubSessionRegistry(TimeProvider clock)
{
    /// <summary>
    /// How long a revocation is remembered. It covers a connection that authenticated just before the revoke
    /// and registers just after it; such a connection is aborted as soon as it registers.
    /// </summary>
    public static readonly TimeSpan RevocationMemory = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, Action>> _connections = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _revoked = new();

    public void Register(Guid sessionId, string connectionId, Action abort)
    {
        _connections.GetOrAdd(sessionId, _ => new()).TryAdd(connectionId, abort);

        // Re-check after adding: a revoke racing with this call either sees the connection or is seen here.
        if (WasRevokedRecently(sessionId))
        {
            Abort(abort);
        }
    }

    public void Unregister(Guid sessionId, string connectionId)
    {
        if (_connections.TryGetValue(sessionId, out var set))
        {
            set.TryRemove(connectionId, out _);
            if (set.IsEmpty)
            {
                _connections.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<string, Action>>(sessionId, set));
            }
        }
    }

    public void Revoke(Guid sessionId)
    {
        var now = clock.GetUtcNow();
        _revoked[sessionId] = now;
        Prune(now);

        if (_connections.TryGetValue(sessionId, out var set))
        {
            foreach (var abort in set.Values)
            {
                Abort(abort);
            }
        }
    }

    private bool WasRevokedRecently(Guid sessionId)
        => _revoked.TryGetValue(sessionId, out var at) && clock.GetUtcNow() - at <= RevocationMemory;

    private void Prune(DateTimeOffset now)
    {
        foreach (var (id, at) in _revoked)
        {
            if (now - at > RevocationMemory)
            {
                _revoked.TryRemove(id, out _);
            }
        }
    }

    private static void Abort(Action abort)
    {
        try
        {
            abort();
        }
        catch (ObjectDisposedException)
        {
            // The connection already went away.
        }
    }
}
