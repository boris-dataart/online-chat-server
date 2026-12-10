using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Presence.Infrastructure.Persistence;

internal sealed class PresenceDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<PresenceDbContext>
{
    protected override string Schema => ModuleSchemas.Presence;

    protected override PresenceDbContext Create(DbContextOptions<PresenceDbContext> options) => new(options);
}
