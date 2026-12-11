using Microsoft.EntityFrameworkCore;

namespace ChatServer.Shared.Outbox;

public static class OutboxModelBuilderExtensions
{
    public const string OutboxTable = "outbox_messages";
    public const string InboxTable = "inbox_messages";

    /// <summary>Adds <c>outbox_messages</c> to the module's own default schema.</summary>
    public static ModelBuilder AddOutbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable(OutboxTable);
            b.HasKey(m => m.Id);
            b.Property(m => m.Id).ValueGeneratedNever();
            b.Property(m => m.Seq).UseIdentityAlwaysColumn();
            b.Property(m => m.Type).HasMaxLength(200);
            b.Property(m => m.Payload).HasColumnType("jsonb");
            b.Property(m => m.CompletedHandlers).HasColumnType("text[]");
            b.HasIndex(m => m.Seq).IsUnique();
            b.HasIndex(m => m.NextAttemptAt).HasFilter("processed_at IS NULL AND dead_at IS NULL");
            b.HasIndex(m => m.ProcessedAt).HasFilter("processed_at IS NOT NULL"); // the retention sweep (ADR-0023)
        });
        return modelBuilder;
    }

    /// <summary>Adds <c>inbox_messages</c> to the module's own default schema.</summary>
    public static ModelBuilder AddInbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable(InboxTable);
            b.HasKey(m => new { m.EventId, m.Handler });
            b.Property(m => m.Handler).HasMaxLength(200);
            b.HasIndex(m => m.ProcessedAt); // the retention sweep (ADR-0023)
        });
        return modelBuilder;
    }
}
