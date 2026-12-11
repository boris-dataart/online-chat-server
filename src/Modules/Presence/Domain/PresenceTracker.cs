using System.Collections.Concurrent;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Presence.Domain;

/// <summary>
/// In-memory, single-instance presence aggregation across tabs (ADR-0008). One SignalR connection = one tab.
/// <list type="bullet">
/// <item>Online: at least one tab active within the AFK threshold (INV-30).</item>
/// <item>AFK: every open tab idle for MORE than the threshold (INV-31).</item>
/// <item>Offline: no open tabs (INV-32).</item>
/// </list>
/// </summary>
internal sealed class PresenceTracker(TimeProvider clock, IOptions<PresenceOptions> options) : IPresenceTracker
{
    private readonly ConcurrentDictionary<UserId, UserTabs> _users = new();
    private readonly TimeSpan _afkThreshold = TimeSpan.FromSeconds(options.Value.AfkThresholdSeconds);

    public void TabConnected(UserId userId, string connectionId) => Touch(userId, connectionId);

    /// <summary>Refreshes a tab that is still connected. An activity report that races a disconnect must not resurrect the tab (INV-32).</summary>
    public void TabActivity(UserId userId, string connectionId)
    {
        if (_users.TryGetValue(userId, out var tabs))
        {
            tabs.Refresh(connectionId, clock.GetUtcNow());
        }
    }

    /// <summary>
    /// The sweeper may retire a user's record between our lookup and our write. A retired record refuses the
    /// touch, so we drop it and retry on a fresh one: a tab can never end up attached to an unreachable record (INV-32).
    /// </summary>
    private void Touch(UserId userId, string connectionId)
    {
        while (true)
        {
            var tabs = _users.GetOrAdd(userId, _ => new UserTabs());
            if (tabs.Touch(connectionId, clock.GetUtcNow()))
            {
                return;
            }

            _users.TryRemove(new KeyValuePair<UserId, UserTabs>(userId, tabs));
        }
    }

    public void TabDisconnected(UserId userId, string connectionId)
    {
        if (_users.TryGetValue(userId, out var tabs))
        {
            tabs.Remove(connectionId);
        }
    }

    public PresenceStatus GetStatus(UserId userId)
        => _users.TryGetValue(userId, out var tabs) ? tabs.Status(clock.GetUtcNow(), _afkThreshold) : PresenceStatus.Offline;

    /// <summary>
    /// Returns users whose aggregated status differs from the last one reported, and records the new one.
    /// Users that went offline and were reported are dropped from memory.
    /// </summary>
    public IReadOnlyList<(UserId UserId, PresenceStatus Status)> CollectChanges()
    {
        var now = clock.GetUtcNow();
        var changes = new List<(UserId, PresenceStatus)>();
        foreach (var (userId, tabs) in _users)
        {
            if (tabs.TryTakeChange(now, _afkThreshold, out var status))
            {
                changes.Add((userId, status));
            }

            if (status == PresenceStatus.Offline && tabs.TryRetire())
            {
                _users.TryRemove(new KeyValuePair<UserId, UserTabs>(userId, tabs));
            }
        }

        return changes;
    }

    private sealed class UserTabs
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, DateTimeOffset> _lastActivity = new(StringComparer.Ordinal);
        private PresenceStatus _reported = PresenceStatus.Offline;

        private bool _retired;

        /// <summary>Retires the record if it holds no tabs and has reported Offline. After this, <see cref="Touch"/> refuses.</summary>
        public bool TryRetire()
        {
            lock (_gate)
            {
                if (_lastActivity.Count == 0 && _reported == PresenceStatus.Offline)
                {
                    _retired = true;
                }

                return _retired;
            }
        }

        public void Refresh(string connectionId, DateTimeOffset now)
        {
            lock (_gate)
            {
                if (!_retired && _lastActivity.ContainsKey(connectionId))
                {
                    _lastActivity[connectionId] = now;
                }
            }
        }

        public bool Touch(string connectionId, DateTimeOffset now)
        {
            lock (_gate)
            {
                if (_retired)
                {
                    return false;
                }

                _lastActivity[connectionId] = now;
                return true;
            }
        }

        public void Remove(string connectionId)
        {
            lock (_gate)
            {
                _lastActivity.Remove(connectionId);
            }
        }

        public PresenceStatus Status(DateTimeOffset now, TimeSpan afkThreshold)
        {
            lock (_gate)
            {
                return Compute(now, afkThreshold);
            }
        }

        public bool TryTakeChange(DateTimeOffset now, TimeSpan afkThreshold, out PresenceStatus status)
        {
            lock (_gate)
            {
                status = Compute(now, afkThreshold);
                if (status == _reported)
                {
                    return false;
                }

                _reported = status;
                return true;
            }
        }

        private PresenceStatus Compute(DateTimeOffset now, TimeSpan afkThreshold)
        {
            if (_lastActivity.Count == 0)
            {
                return PresenceStatus.Offline;
            }

            // Online while ANY tab was active within the threshold; AFK only when idle MORE than it.
            foreach (var last in _lastActivity.Values)
            {
                if (now - last <= afkThreshold)
                {
                    return PresenceStatus.Online;
                }
            }

            return PresenceStatus.Afk;
        }
    }
}
