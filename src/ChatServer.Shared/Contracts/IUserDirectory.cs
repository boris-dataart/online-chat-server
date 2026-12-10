using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>Public projection of a user, safe to hand to other modules.</summary>
public sealed record UserSummary(UserId Id, string Username);

/// <summary>Implemented by Identity. Read-only lookups for other modules.</summary>
public interface IUserDirectory
{
    Task<UserSummary?> FindByIdAsync(UserId id, CancellationToken cancellationToken);

    Task<UserSummary?> FindByUsernameAsync(string username, CancellationToken cancellationToken);

    /// <summary>Batch lookup; ids that do not exist (e.g. deleted accounts) are simply absent from the result.</summary>
    Task<IReadOnlyDictionary<UserId, UserSummary>> FindManyAsync(IReadOnlyCollection<UserId> ids, CancellationToken cancellationToken);
}
