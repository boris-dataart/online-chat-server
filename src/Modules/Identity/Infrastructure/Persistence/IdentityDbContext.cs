using ChatServer.Modules.Identity.Domain;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Identity.Infrastructure.Persistence;

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ModuleSchemas.Identity);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<User>(b =>
        {
            b.HasKey(u => u.Id);
            b.Property(u => u.Email).HasMaxLength(320);
            b.Property(u => u.NormalizedEmail).HasMaxLength(320);
            b.Property(u => u.Username).HasMaxLength(Limits.MaxUsernameLength);
            b.Property(u => u.NormalizedUsername).HasMaxLength(Limits.MaxUsernameLength);
            b.HasIndex(u => u.NormalizedEmail).IsUnique();
            b.HasIndex(u => u.NormalizedUsername).IsUnique();
        });

        modelBuilder.Entity<Session>(b =>
        {
            b.HasKey(s => s.Id);
            b.Property(s => s.TokenHash).HasMaxLength(32);
            b.Property(s => s.UserAgent).HasMaxLength(512);
            b.Property(s => s.IpAddress).HasMaxLength(64);
            b.HasIndex(s => s.TokenHash).IsUnique();
            b.HasIndex(s => s.UserId);
            // The two sweeps of UnusedSessionSweeper: unused sessions by age, and long-closed ones (INV-28).
            b.HasIndex(s => s.CreatedAt).HasDatabaseName("ix_sessions_unused_created_at")
                .HasFilter("revoked_at IS NULL AND last_seen_at <= created_at");
            b.HasIndex(s => s.ExpiresAt);
            b.HasIndex(s => s.RevokedAt).HasFilter("revoked_at IS NOT NULL");
            b.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PasswordResetToken>(b =>
        {
            b.HasKey(t => t.Id);
            b.Property(t => t.TokenHash).HasMaxLength(32);
            b.HasIndex(t => t.TokenHash).IsUnique();
            b.HasIndex(t => t.ExpiresAt);
            b.HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
