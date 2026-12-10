using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Identity.Infrastructure.Persistence;

internal sealed class IdentityDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<IdentityDbContext>
{
    protected override string Schema => ModuleSchemas.Identity;

    protected override IdentityDbContext Create(DbContextOptions<IdentityDbContext> options) => new(options);
}
