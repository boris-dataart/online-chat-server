using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>Implemented by Social. Decides whether two users may exchange personal messages.</summary>
public interface IDirectChatPolicy
{
    Task<DirectChatState> GetStateAsync(UserId a, UserId b, CancellationToken cancellationToken);
}
