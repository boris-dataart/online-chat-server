using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>Implemented by Social. Decides whether two users may exchange personal messages.</summary>
public interface IDirectChatPolicy
{
    Task<DirectChatState> GetStateAsync(UserId a, UserId b, CancellationToken cancellationToken);

    /// <summary>
    /// The state of the chat with each of <paramref name="peers"/>, from <paramref name="viewer"/>'s side, in one read (ADR-0025).
    /// A ban by the peer reads as <see cref="DirectChatStanding.Ended"/>, never as a ban. Every peer is in the result; a caller
    /// treats a missing peer as unknown and lists nothing for it (INV-52).
    /// </summary>
    Task<IReadOnlyDictionary<UserId, DirectChatStanding>> GetStandingsAsync(
        UserId viewer, IReadOnlyCollection<UserId> peers, CancellationToken cancellationToken);
}
