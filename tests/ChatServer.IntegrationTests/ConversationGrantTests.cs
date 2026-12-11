using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>INV-52, ADR-0040: the grant the hub tags a subscription with agrees with the access, and fails closed.</summary>
public sealed class ConversationGrantTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Joined = new(2026, 12, 10, 8, 30, 0, TimeSpan.Zero);

    private async Task<(ConversationAccess Access, ConversationGrant Grant)> AskAsync(ConversationId conversation, UserId user)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<IConversationAccessQuery>();
        return (await query.GetAccessAsync(conversation, user, Ct), await query.GetGrantAsync(conversation, user, Ct));
    }

    private async Task<(Guid Room, ConversationId Conversation)> RoomAsync()
    {
        var (room, conversation) = (Guid.CreateVersion7(), ConversationId.New());
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            room, "grant-" + room.ToString("N")[^12..], Guid.CreateVersion7());
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", conversation.Value, room);
        return (room, conversation);
    }

    [Fact]
    public async Task INV52_a_room_member_is_granted_read_write_with_the_version_of_the_membership()
    {
        var (room, conversation) = await RoomAsync();
        var user = UserId.New();
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, $3)", room, user.Value, Joined);

        var (access, grant) = await AskAsync(conversation, user);

        Assert.Equal(ConversationAccess.ReadWrite, access);
        Assert.Equal(new ConversationGrant(ConversationAccess.ReadWrite, Joined), grant);
    }

    [Fact]
    public async Task INV52_INV68_a_user_who_is_not_a_member_or_is_banned_or_was_removed_is_denied_with_no_version()
    {
        var (room, conversation) = await RoomAsync();
        var (outsider, banned) = (UserId.New(), UserId.New());
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, $3)", room, banned.Value, Joined);
        await fx.ExecuteAsync("INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", room, banned.Value, Guid.CreateVersion7());

        foreach (var user in new[] { outsider, banned }) // a ban outranks a stale membership row
        {
            var (access, grant) = await AskAsync(conversation, user);
            Assert.Equal(ConversationAccess.Denied, access);
            Assert.Equal(ConversationGrant.Denied, grant);
        }
    }

    [Fact]
    public async Task INV52_a_missing_conversation_is_denied()
    {
        var (access, grant) = await AskAsync(ConversationId.New(), UserId.New());

        Assert.Equal(ConversationAccess.Denied, access);
        Assert.Equal(ConversationGrant.Denied, grant);
    }

    [Fact]
    public async Task INV41_INV52_a_frozen_direct_chat_is_read_only_and_an_active_one_read_write_neither_with_a_version()
    {
        var (a, b, c) = (UserId.New(), UserId.New(), UserId.New());
        var frozen = ConversationId.New();
        var active = ConversationId.New();
        var (low, high) = a.Value.CompareTo(b.Value) < 0 ? (a.Value, b.Value) : (b.Value, a.Value);
        await fx.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, direct_user_low_id, direct_user_high_id, created_at) VALUES ($1, 2, $2, $3, now())", frozen.Value, low, high);
        await fx.ExecuteAsync("INSERT INTO social.user_bans (banner_id, banned_id, created_at) VALUES ($1, $2, now())", a.Value, b.Value);
        var (low2, high2) = a.Value.CompareTo(c.Value) < 0 ? (a.Value, c.Value) : (c.Value, a.Value);
        await fx.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, direct_user_low_id, direct_user_high_id, created_at) VALUES ($1, 2, $2, $3, now())", active.Value, low2, high2);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low2, high2);

        Assert.Equal((ConversationAccess.ReadOnly, new ConversationGrant(ConversationAccess.ReadOnly, null)), await AskAsync(frozen, a));
        Assert.Equal((ConversationAccess.ReadWrite, new ConversationGrant(ConversationAccess.ReadWrite, null)), await AskAsync(active, a));
        Assert.Equal((ConversationAccess.Denied, ConversationGrant.Denied), await AskAsync(frozen, c)); // not a participant
    }
}
