using ChatServer.Modules.Messaging.Domain;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Messaging.Infrastructure.Persistence;

internal sealed class MessagingDbContext(DbContextOptions<MessagingDbContext> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<ReadMarker> ReadMarkers => Set<ReadMarker>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ModuleSchemas.Messaging);
        modelBuilder.AddOutbox();
        modelBuilder.AddInbox();

        modelBuilder.Entity<Conversation>(b =>
        {
            b.ToTable(t => t.HasCheckConstraint(
                "ck_conversations_shape",
                "(kind = 1 AND room_id IS NOT NULL AND direct_user_low_id IS NULL AND direct_user_high_id IS NULL) OR " +
                "(kind = 2 AND room_id IS NULL AND direct_user_low_id IS NOT NULL AND direct_user_high_id IS NOT NULL " +
                "AND direct_user_low_id < direct_user_high_id)"));
            b.HasKey(c => c.Id);
            b.Property(c => c.Kind).HasConversion<short>();
            b.HasIndex(c => c.RoomId).IsUnique().HasFilter("room_id IS NOT NULL");
            b.HasIndex(c => new { c.DirectUserLowId, c.DirectUserHighId }).IsUnique().HasFilter("kind = 2");
            b.HasIndex(c => c.DirectUserHighId);
        });

        modelBuilder.Entity<Message>(b =>
        {
            b.ToTable(t => t.HasCheckConstraint(
                "ck_messages_text_max_bytes",
                $"text IS NULL OR octet_length(text) <= {Limits.MaxMessageTextBytes}"));
            b.HasKey(m => m.Id);
            b.Property(m => m.Id).UseIdentityAlwaysColumn();
            // Keyset paging for infinite scroll over 10k+ histories (INV-05).
            b.HasIndex(m => new { m.ConversationId, m.Id }).IsDescending(false, true);
            b.HasOne<Conversation>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Message>().WithMany().HasForeignKey(m => m.ReplyToId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ReadMarker>(b =>
        {
            b.HasKey(r => new { r.ConversationId, r.UserId });
            b.HasIndex(r => r.UserId);
            b.HasOne<Conversation>().WithMany().HasForeignKey(r => r.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
