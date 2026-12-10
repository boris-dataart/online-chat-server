using ChatServer.Shared.Modules;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Presence.Infrastructure.Persistence;

/// <summary>
/// Presence is in-memory (ADR-0008). This context has no entities; its migrations history table
/// reserves the <c>presence</c> schema so the module→schema map stays uniform.
/// </summary>
internal sealed class PresenceDbContext(DbContextOptions<PresenceDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.HasDefaultSchema(ModuleSchemas.Presence);
}
