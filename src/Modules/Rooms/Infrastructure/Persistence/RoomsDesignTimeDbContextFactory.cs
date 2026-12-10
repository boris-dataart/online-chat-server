using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Infrastructure.Persistence;

internal sealed class RoomsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<RoomsDbContext>
{
    protected override string Schema => ModuleSchemas.Rooms;

    protected override RoomsDbContext Create(DbContextOptions<RoomsDbContext> options) => new(options);
}
