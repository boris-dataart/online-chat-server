using ChatServer.Modules.Social.Domain;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Infrastructure.Persistence;

internal sealed class SocialDbContext(DbContextOptions<SocialDbContext> options) : DbContext(options)
{
    public DbSet<FriendRequest> FriendRequests => Set<FriendRequest>();

    public DbSet<Friendship> Friendships => Set<Friendship>();

    public DbSet<UserBan> UserBans => Set<UserBan>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ModuleSchemas.Social);
        modelBuilder.AddOutbox();
        modelBuilder.AddInbox();

        modelBuilder.Entity<FriendRequest>(b =>
        {
            b.HasKey(r => r.Id);
            b.Property(r => r.Message).HasMaxLength(Limits.MaxFriendRequestTextLength);
            b.HasIndex(r => new { r.FromUserId, r.ToUserId }).IsUnique();
            b.HasIndex(r => r.ToUserId);
            b.Property(r => r.PairLow).HasComputedColumnSql("least(from_user_id, to_user_id)", stored: true);
            b.Property(r => r.PairHigh).HasComputedColumnSql("greatest(from_user_id, to_user_id)", stored: true);
            b.HasIndex(r => new { r.PairLow, r.PairHigh }).IsUnique();
            b.ToTable(t => t.HasCheckConstraint("ck_friend_requests_not_self", "from_user_id <> to_user_id"));
        });

        modelBuilder.Entity<Friendship>(b =>
        {
            b.HasKey(f => new { f.UserLowId, f.UserHighId });
            b.HasIndex(f => f.UserHighId);
            b.ToTable(t => t.HasCheckConstraint("ck_friendships_canonical_order", "user_low_id < user_high_id"));
        });

        modelBuilder.Entity<UserBan>(b =>
        {
            b.HasKey(x => new { x.BannerId, x.BannedId });
            b.HasIndex(x => x.BannedId);
            b.ToTable(t => t.HasCheckConstraint("ck_user_bans_not_self", "banner_id <> banned_id"));
        });
    }
}
