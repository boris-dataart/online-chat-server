using ChatServer.Modules.Rooms.Domain;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Infrastructure.Persistence;

internal sealed class RoomsDbContext(DbContextOptions<RoomsDbContext> options) : DbContext(options)
{
    public DbSet<Room> Rooms => Set<Room>();

    public DbSet<RoomMember> Members => Set<RoomMember>();

    public DbSet<RoomBan> Bans => Set<RoomBan>();

    public DbSet<RoomInvitation> Invitations => Set<RoomInvitation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ModuleSchemas.Rooms);
        modelBuilder.AddOutbox();
        modelBuilder.AddInbox();

        modelBuilder.Entity<Room>(b =>
        {
            b.ToTable(t => t.HasCheckConstraint("ck_rooms_visibility", "visibility IN (1, 2)"));
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(Limits.MaxRoomNameLength);
            b.Property(r => r.NormalizedName).HasMaxLength(Limits.MaxRoomNameLength);
            b.Property(r => r.Description).HasMaxLength(Limits.MaxRoomDescriptionLength);
            b.Property(r => r.Visibility).HasConversion<short>();
            b.HasIndex(r => r.NormalizedName).IsUnique();
            b.HasIndex(r => r.OwnerId);
            b.HasIndex(r => r.Visibility);
        });

        modelBuilder.Entity<RoomMember>(b =>
        {
            b.ToTable("room_members", t => t.HasCheckConstraint("ck_room_members_role", "role IN (1, 2, 3)"));
            b.HasKey(m => new { m.RoomId, m.UserId });
            b.Property(m => m.Role).HasConversion<short>();
            b.HasIndex(m => m.UserId);
            // INV-61: at most one owner row per room.
            b.HasIndex(m => m.RoomId).IsUnique().HasFilter("role = 3").HasDatabaseName("ux_room_members_single_owner");
            b.HasOne<Room>().WithMany().HasForeignKey(m => m.RoomId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoomBan>(b =>
        {
            b.ToTable("room_bans");
            b.HasKey(x => new { x.RoomId, x.UserId });
            b.HasIndex(x => x.UserId); // user-scoped lookups: observer source, account deletion
            b.Property(x => x.BannedBy).IsRequired();
            b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoomInvitation>(b =>
        {
            b.ToTable("room_invitations");
            b.HasKey(i => i.Id);
            b.HasIndex(i => new { i.RoomId, i.InviteeId }).IsUnique();
            b.HasIndex(i => i.InviteeId);
            b.HasIndex(i => i.InviterId);
            b.HasOne<Room>().WithMany().HasForeignKey(i => i.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
