using ChatServer.Shared.Primitives;

namespace ChatServer.Host.Realtime;

/// <summary>
/// Which connections (tabs) of which user are in which conversation group. Needed because SignalR can only
/// remove a connection id from a group, while a lost-access event knows only the user (INV-68).
/// </summary>
internal sealed class ConversationSubscriptions
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (UserId User, HashSet<ConversationId> Conversations)> _byConnection = new(StringComparer.Ordinal);

    public void Add(string connectionId, UserId user, ConversationId conversation)
    {
        lock (_gate)
        {
            if (!_byConnection.TryGetValue(connectionId, out var entry))
            {
                entry = (user, []);
                _byConnection[connectionId] = entry;
            }

            entry.Conversations.Add(conversation);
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

    public void RemoveConnection(string connectionId)
    {
        lock (_gate)
        {
            _byConnection.Remove(connectionId);
        }
    }

    public IReadOnlyList<string> ConnectionsIn(ConversationId conversation)
    {
        lock (_gate)
        {
            return [.. _byConnection
                .Where(kv => kv.Value.Conversations.Contains(conversation))
                .Select(kv => kv.Key)];
        }
    }

    /// <summary>The connections (tabs) subscribed to the conversation, grouped by their user.</summary>
    public IReadOnlyDictionary<UserId, IReadOnlyList<string>> ConnectionsByUser(ConversationId conversation)
    {
        lock (_gate)
        {
            return _byConnection
                .Where(kv => kv.Value.Conversations.Contains(conversation))
                .GroupBy(kv => kv.Value.User, kv => kv.Key)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g]);
        }
    }

    public IReadOnlyList<string> ConnectionsOf(UserId user, ConversationId conversation)
    {
        lock (_gate)
        {
            return [.. _byConnection
                .Where(kv => kv.Value.User == user && kv.Value.Conversations.Contains(conversation))
                .Select(kv => kv.Key)];
        }
    }
}
