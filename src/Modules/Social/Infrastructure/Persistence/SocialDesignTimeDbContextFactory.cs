using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Infrastructure.Persistence;

internal sealed class SocialDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<SocialDbContext>
{
    protected override string Schema => ModuleSchemas.Social;

    protected override SocialDbContext Create(DbContextOptions<SocialDbContext> options) => new(options);
}
