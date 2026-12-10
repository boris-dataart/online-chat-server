using ChatServer.Shared.Modules;
using ChatServer.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Attachments.Infrastructure.Persistence;

internal sealed class AttachmentsDesignTimeDbContextFactory : ModuleDesignTimeDbContextFactory<AttachmentsDbContext>
{
    protected override string Schema => ModuleSchemas.Attachments;

    protected override AttachmentsDbContext Create(DbContextOptions<AttachmentsDbContext> options) => new(options);
}
