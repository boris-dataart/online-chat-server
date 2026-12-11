using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Logging;

namespace ChatServer.Host.Realtime;

/// <summary>
/// Tracks which open hub connections belong to which session so a revoked session's connections can be closed
/// at once (INV-24). Authentication only runs when a connection is established; without this, a revoked or
/// deleted account's open tab would keep receiving pushes.
/// </summary>
/// <remarks>All state changes happen under one lock; aborts run outside it so a slow abort blocks nobody.</remarks>
internal sealed class HubSessionRegistry(TimeProvider clock, ILogger<HubSessionRegistry>? logger = null) : IOpenConnectionSessions
{
    /// <summary>
    /// How long a revocation is remembered. It covers a connection that authenticated just before the revoke
    /// and registers just after it; such a connection is aborted as soon as it registers.
    /// </summary>
    public static readonly TimeSpan RevocationMemory = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Dictionary<string, Action>> _connections = [];
    private readonly Dictionary<Guid, Guid> _owners = [];
    private readonly Dictionary<Guid, DateTimeOffset> _revoked = [];

    public void Register(Guid sessionId, Guid userId, string connectionId, Action abort)
    {
        bool revoked;
        lock (_gate)
        {
            if (!_connections.TryGetValue(sessionId, out var set))
            {
                _connections[sessionId] = set = [];
            }

            _owners[sessionId] = userId;
            set[connectionId] = abort;
            revoked = _revoked.TryGetValue(sessionId, out var at) && clock.GetUtcNow() - at <= RevocationMemory;
        }

        if (revoked)
        {
            Abort(sessionId, connectionId, abort);
        }
    }

    /// <summary>Sessions with at least one registered connection; Identity checks them for expiry (ADR-0027).</summary>
    public IReadOnlyCollection<OpenSession> OpenSessions()
    {
        lock (_gate)
        {
            return [.. _connections.Keys.Select(id => new OpenSession(new SessionId(id), new UserId(_owners[id])))];
        }
    }

    public void Unregister(Guid sessionId, string connectionId)
    {
        lock (_gate)
        {
            if (_connections.TryGetValue(sessionId, out var set))
            {
                set.Remove(connectionId);
                if (set.Count == 0)
                {
                    _connections.Remove(sessionId);
                    _owners.Remove(sessionId);
                }
            }
        }
    }

    public void Revoke(Guid sessionId)
    {
        List<(string ConnectionId, Action Abort)> toAbort = [];
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            _revoked[sessionId] = now;
            foreach (var (id, at) in _revoked.Where(kv => now - kv.Value > RevocationMemory).ToList())
            {
                _revoked.Remove(id);
            }

            if (_connections.TryGetValue(sessionId, out var set))
            {
                toAbort = [.. set.Select(kv => (kv.Key, kv.Value))];
            }
        }

        // One failing abort must not leave the session's other connections open.
        foreach (var (connectionId, abort) in toAbort)
        {
            Abort(sessionId, connectionId, abort);
        }
    }

    private void Abort(Guid sessionId, string connectionId, Action abort)
    {
        try
        {
            abort();
        }
        catch (ObjectDisposedException)
        {
            // The connection already went away.
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not abort connection {ConnectionId} of revoked session {SessionId}.", connectionId, sessionId);
        }
    }
}
