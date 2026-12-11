using ChatServer.Modules.Attachments.Domain;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Attachments.Infrastructure.Persistence;

internal sealed class AttachmentsDbContext(DbContextOptions<AttachmentsDbContext> options) : DbContext(options)
{
    public DbSet<Attachment> Attachments => Set<Attachment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ModuleSchemas.Attachments);
        modelBuilder.AddInbox();

        modelBuilder.Entity<Attachment>(b =>
        {
            b.ToTable(t => t.HasCheckConstraint(
                "ck_attachments_size_by_kind",
                $"size_bytes >= 0 AND ((kind = 1 AND size_bytes <= {Limits.MaxImageBytes}) OR " +
                $"(kind = 2 AND size_bytes <= {Limits.MaxFileBytes}))"));
            b.HasKey(a => a.Id);
            b.Property(a => a.Kind).HasConversion<short>();
            b.Property(a => a.OriginalFileName).HasMaxLength(Limits.MaxFileNameLength);
            b.Property(a => a.ContentType).HasMaxLength(255);
            b.Property(a => a.StorageKey).HasMaxLength(128);
            b.Property(a => a.Comment).HasMaxLength(Limits.MaxAttachmentCommentLength);
            b.HasIndex(a => a.StorageKey).IsUnique();
            b.HasIndex(a => a.ConversationId);
            b.HasIndex(a => a.MessageId);
            // The upload budget sums one user's recent uploads (INV-102); the size is included so the index alone answers it.
            b.HasIndex(a => new { a.UploaderId, a.CreatedAt }).IncludeProperties(a => a.SizeBytes);
            // Claims are looked up by token when a send releases or binds them (ADR-0024); most rows have none.
            b.HasIndex(a => a.ClaimToken).HasFilter("claim_token IS NOT NULL");
        });
    }
}
