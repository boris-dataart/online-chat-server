using ChatServer.Modules.Identity.Domain;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Identity.Application;

internal sealed class UserDirectory(IdentityDbContext db) : IUserDirectory
{
    public async Task<UserSummary?> FindByIdAsync(UserId id, CancellationToken cancellationToken)
        => await db.Users.AsNoTracking()
            .Where(u => u.Id == id.Value)
            .Select(u => new UserSummary(new UserId(u.Id), u.Username))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<UserSummary?> FindByUsernameAsync(string username, CancellationToken cancellationToken)
    {
        var normalized = User.Normalize(username);
        return await db.Users.AsNoTracking()
            .Where(u => u.NormalizedUsername == normalized)
            .Select(u => new UserSummary(new UserId(u.Id), u.Username))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<UserId, UserSummary>> FindManyAsync(
        IReadOnlyCollection<UserId> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<UserId, UserSummary>();
        }

        var raw = ids.Select(i => i.Value).ToArray();
        var rows = await db.Users.AsNoTracking()
            .Where(u => raw.Contains(u.Id))
            .Select(u => new UserSummary(new UserId(u.Id), u.Username))
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id);
    }

    public async Task<IReadOnlySet<UserId>> FindExistingIdsAsync(
        IReadOnlyCollection<UserId> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return new HashSet<UserId>();
        }

        var raw = ids.Select(i => i.Value).ToArray();
        var found = await db.Users.AsNoTracking()
            .Where(u => raw.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);
        return found.Select(id => new UserId(id)).ToHashSet();
    }
}
