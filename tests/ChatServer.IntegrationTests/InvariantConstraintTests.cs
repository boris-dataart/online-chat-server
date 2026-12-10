using Npgsql;

namespace ChatServer.IntegrationTests;

/// <summary>Database-level backstops for invariants in docs/invariants.md.</summary>
public sealed class InvariantConstraintTests(ChatServerFixture fx)
{
    [Fact]
    public async Task INV10_message_text_limit_is_3072_utf8_bytes_not_characters()
    {
        var conversationId = await CreateRoomConversationAsync();
        var exactly3072Bytes = new string('é', 1536); // 'é' is 2 bytes in UTF-8
        var insert = "INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, $3, now())";

        await fx.ExecuteAsync(insert, conversationId, Guid.CreateVersion7(), exactly3072Bytes);

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => fx.ExecuteAsync(insert, conversationId, Guid.CreateVersion7(), exactly3072Bytes + "a"));
        Assert.Equal("ck_messages_text_max_bytes", ex.ConstraintName);
    }

    [Fact]
    public async Task INV65_room_ban_requires_banned_by()
    {
        var nullable = await fx.ScalarAsync<string>(
            "SELECT is_nullable FROM information_schema.columns " +
            "WHERE table_schema = 'rooms' AND table_name = 'room_bans' AND column_name = 'banned_by'");

        Assert.Equal("NO", nullable);
    }

    [Fact]
    public async Task INV61_room_has_at_most_one_owner()
    {
        var roomId = await CreateRoomAsync();
        var insert = "INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())";
        await fx.ExecuteAsync(insert, roomId, Guid.CreateVersion7());

        var ex = await Assert.ThrowsAsync<PostgresException>(() => fx.ExecuteAsync(insert, roomId, Guid.CreateVersion7()));
        Assert.Equal("ux_room_members_single_owner", ex.ConstraintName);
    }

    [Fact]
    public async Task INV60_room_names_unique_case_insensitively()
    {
        var name = "Room-" + Guid.NewGuid().ToString("N")[..8];
        await CreateRoomAsync(name);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => CreateRoomAsync(name.ToLowerInvariant()));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
    }

    [Fact]
    public async Task INV11_INV12_attachment_size_limit_depends_on_kind()
    {
        var insert = "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, " +
                     "size_bytes, kind, storage_key, created_at) VALUES ($1, $2, $3, 'a.bin', 'application/octet-stream', $4, $5, $6, now())";
        object[] Row(long size, short kind) =>
            [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), size, kind, Guid.NewGuid().ToString("N")];

        await fx.ExecuteAsync(insert, Row(20L * 1024 * 1024, 2));
        await fx.ExecuteAsync(insert, Row(3L * 1024 * 1024, 1));

        await Assert.ThrowsAsync<PostgresException>(() => fx.ExecuteAsync(insert, Row((20L * 1024 * 1024) + 1, 2)));
        await Assert.ThrowsAsync<PostgresException>(() => fx.ExecuteAsync(insert, Row((3L * 1024 * 1024) + 1, 1)));
    }

    private async Task<Guid> CreateRoomAsync(string? name = null)
    {
        var id = Guid.CreateVersion7();
        name ??= "room-" + id.ToString("N");
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) " +
            "VALUES ($1, $2, upper($2), '', 1, $3, now())",
            id, name, Guid.CreateVersion7());
        return id;
    }

    private async Task<Guid> CreateRoomConversationAsync()
    {
        var id = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())",
            id, Guid.CreateVersion7());
        return id;
    }
}
