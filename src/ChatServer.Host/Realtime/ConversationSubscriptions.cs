using ChatServer.Shared.Primitives;

namespace ChatServer.Host.Realtime;

/// <summary>
/// Which connections (tabs) of which user are in which conversation group. Needed because SignalR can only
/// remove a connection id from a group, while a lost-access event knows only the user (INV-68).
/// Each subscription carries the version of the room membership it was granted under (ADR-0040), so a removal that
/// describes an older membership can leave it alone.
/// Everything that changes a tab's tag <b>and</b> its SignalR group membership (a join, a leave, a removal) holds that
/// connection's <see cref="LockAsync"/> (or <see cref="TryLockAsync"/>) across both steps. So a removal always sees the tag a join has just written, and a
/// group change never lands after a later one for the same tab: no step has to be undone by a compensating add.
/// </summary>
internal sealed class ConversationSubscriptions
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _byConnection = new(StringComparer.Ordinal);

    /// <summary>One tab: its user, what it is subscribed to, and the lock that serialises changes to it. They live and die together.</summary>
    private sealed class Entry(UserId user)
    {
        public UserId User { get; } = user;

        public Dictionary<ConversationId, DateTimeOffset?> Conversations { get; } = [];

        public SemaphoreSlim TabLock { get; } = new(1, 1);
    }

    /// <summary>
    /// Serialises the changes to one connection's subscriptions and group memberships. Dispose the result to release it.
    /// Hold it only across the tag change and the group call, never across an access check. A join uses this: it creates the
    /// tab's entry if there is none yet. Anything that only undoes or removes must use <see cref="TryLockAsync"/> instead, so it
    /// never recreates the entry of a connection that already disconnected.
    /// </summary>
    public async Task<IDisposable> LockAsync(string connectionId, UserId user, CancellationToken cancellationToken)
    {
        Entry entry;
        lock (_gate)
        {
            if (!_byConnection.TryGetValue(connectionId, out entry!))
            {
                entry = new Entry(user);
                _byConnection[connectionId] = entry;
            }
        }

        return await AcquireAsync(entry, cancellationToken);
    }

    /// <summary>As <see cref="LockAsync"/>, for a connection that is already tracked. Null when it is not (it never joined, or it disconnected).</summary>
    public async Task<IDisposable?> TryLockAsync(string connectionId, CancellationToken cancellationToken)
    {
        Entry? entry;
        lock (_gate)
        {
            _byConnection.TryGetValue(connectionId, out entry);
        }

        return entry is null ? null : await AcquireAsync(entry, cancellationToken);
    }

    private static async Task<IDisposable> AcquireAsync(Entry entry, CancellationToken cancellationToken)
    {
        await entry.TabLock.WaitAsync(cancellationToken);
        return new Releaser(entry.TabLock);
    }

    /// <summary>Whether the connection has an entry (used to prove a disconnect left nothing behind).</summary>
    internal bool IsTracked(string connectionId)
    {
        lock (_gate)
        {
            return _byConnection.ContainsKey(connectionId);
        }
    }

    private sealed class Releaser(SemaphoreSlim tabLock) : IDisposable
    {
        private SemaphoreSlim? _tabLock = tabLock;

        public void Dispose() => Interlocked.Exchange(ref _tabLock, null)?.Release();
    }

    /// <summary>
    /// Tracks the subscription. <paramref name="membershipVersion"/> is the version it was last validated under (null for a
    /// conversation without memberships); adding again replaces it.
    /// </summary>
    public void Add(string connectionId, UserId user, ConversationId conversation, DateTimeOffset? membershipVersion = null)
    {
        lock (_gate)
        {
            if (!_byConnection.TryGetValue(connectionId, out var entry))
            {
                entry = new Entry(user);
                _byConnection[connectionId] = entry;
            }

            entry.Conversations[conversation] = membershipVersion;
        }
    }

    public void Remove(string connectionId, ConversationId conversation)
    {
        lock (_gate)
        {
            if (_byConnection.TryGetValue(connectionId, out var entry))
            {
                entry.Conversations.Remove(conversation);
            }
        }
    }

    /// <summary>
    /// True when the connection is tracked in the conversation and a removal that ends the membership
    /// <paramref name="endedVersion"/> applies to it (null: any). Read it under <see cref="LockAsync"/> and act on the answer
    /// before releasing, and no join can change the tag in between.
    /// </summary>
    public bool IsCovered(string connectionId, ConversationId conversation, DateTimeOffset? endedVersion)
    {
        lock (_gate)
        {
            return _byConnection.TryGetValue(connectionId, out var entry)
                && entry.Conversations.TryGetValue(conversation, out var version)
                && IsCoveredBy(version, endedVersion);
        }
    }

    /// <summary>
    /// True when a removal that ends the membership <paramref name="endedVersion"/> applies to a subscription validated under
    /// <paramref name="subscriptionVersion"/>. An unknown version on either side applies (fail closed: losing a feed is
    /// repaired by the next join, keeping one is a leak, INV-68). The same version applies too.
    /// </summary>
    internal static bool IsCoveredBy(DateTimeOffset? subscriptionVersion, DateTimeOffset? endedVersion)
        => subscriptionVersion is not { } granted || endedVersion is not { } ended || granted <= ended;

    public void RemoveConnection(string connectionId)
    {
        lock (_gate)
        {
            _byConnection.Remove(connectionId); // the lock goes with the entry
        }
    }

    public IReadOnlyList<string> ConnectionsIn(ConversationId conversation)
    {
        lock (_gate)
        {
            return [.. _byConnection
                .Where(kv => kv.Value.Conversations.ContainsKey(conversation))
                .Select(kv => kv.Key)];
        }
    }

    /// <summary>The connections (tabs) subscribed to the conversation, grouped by their user.</summary>
    public IReadOnlyDictionary<UserId, IReadOnlyList<string>> ConnectionsByUser(ConversationId conversation)
    {
        lock (_gate)
        {
            return _byConnection
                .Where(kv => kv.Value.Conversations.ContainsKey(conversation))
                .GroupBy(kv => kv.Value.User, kv => kv.Key)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g]);
        }
    }

    /// <summary>
    /// The user's tabs subscribed to the conversation. With <paramref name="endedVersion"/>, only those a removal of that
    /// membership applies to (see <see cref="IsCoveredBy"/>).
    /// </summary>
    public IReadOnlyList<string> ConnectionsOf(UserId user, ConversationId conversation, DateTimeOffset? endedVersion = null)
    {
        lock (_gate)
        {
            return [.. _byConnection
                .Where(kv => kv.Value.User == user
                    && kv.Value.Conversations.TryGetValue(conversation, out var version)
                    && IsCoveredBy(version, endedVersion))
                .Select(kv => kv.Key)];
        }
    }
}
