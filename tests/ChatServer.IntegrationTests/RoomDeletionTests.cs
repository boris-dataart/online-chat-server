using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>INV-70 + INV-54: room deletion removes messages, attachment rows, then attachment files.</summary>
public sealed class RoomDeletionTests(ChatServerFixture fx)
{
    [Fact]
    public async Task INV70_INV54_room_deleted_purges_messages_rows_then_files()
    {
        var roomId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", conversationId, roomId);
        await fx.ExecuteAsync(
            "INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'hi', now())",
            conversationId, Guid.CreateVersion7());

        var key = $"2026/12/{Guid.NewGuid():N}";
        var file = Path.Combine(fx.AttachmentRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3], TestContext.Current.CancellationToken);
        await fx.ExecuteAsync(
            "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
            "VALUES ($1, $2, $3, 'spec-v3.pdf', 'application/pdf', 3, 2, $4, now())",
            Guid.CreateVersion7(), conversationId, Guid.CreateVersion7(), key);

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
            await events.PublishAsync(new RoomDeleted(new RoomId(roomId)), TestContext.Current.CancellationToken);
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", conversationId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", conversationId));
        Assert.False(File.Exists(file));
    }
}
