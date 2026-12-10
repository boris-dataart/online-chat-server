using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Messaging.Infrastructure.Persistence;

internal sealed class MessagingDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<MessagingDbContext>
{
    protected override string Schema => ModuleSchemas.Messaging;

    protected override MessagingDbContext Create(DbContextOptions<MessagingDbContext> options) => new(options);
}
