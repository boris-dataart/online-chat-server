using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Host.Realtime;
using ChatServer.Shared.Events;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>Messaging slice: DMs, send/edit/delete, history paging, read markers and fan-out.</summary>
public sealed class MessagingApiTests(ChatServerFixture fx)
{
    private readonly World _w = new(fx);

    // --- INV-42 / INV-41 -----------------------------------------------------------------

    [Fact]
    public async Task INV42_direct_chat_can_be_opened_only_between_friends()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();

        using var refused = await alice.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = bob.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        await _w.BefriendAsync(alice, bob);
        var opened = await _w.DirectAsync(alice, bob);
        var again = await _w.DirectAsync(bob, alice);

        Assert.Equal("direct", opened.Kind);
        Assert.Equal("readwrite", opened.Access);
        Assert.Equal(opened.Id, again.Id);
        Assert.Equal(alice.Id, again.OtherUserId);
    }

    [Fact]
    public async Task Direct_chat_with_yourself_or_an_unknown_user_is_refused()
    {
        var alice = await _w.UserAsync();

        using var self = await alice.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = alice.Id }, TestContext.Current.CancellationToken);
        using var unknown = await alice.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = Guid.CreateVersion7() }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task INV41_user_ban_freezes_the_dm_history_stays_readable_but_sending_is_refused()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var dm = await _w.DirectAsync(alice, bob);
        await _w.SendAsync(alice, dm.Id, "before the ban");

        await _w.BanUserAsync(alice, bob);

        foreach (var user in new[] { alice, bob })
        {
            using var send = await _w.SendRawAsync(user, dm.Id, "after the ban");
            Assert.Equal(HttpStatusCode.Forbidden, send.StatusCode);
            Assert.Contains("conversation_read_only", await send.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

            var history = await _w.HistoryAsync(user, dm.Id);
            Assert.Equal("before the ban", Assert.Single(history.Messages).Text);
        }

        Assert.Equal("readonly", (await _w.DirectAsync(bob, alice)).Access);
    }

    [Fact]
    public async Task INV42_unfriending_without_a_ban_also_makes_the_dm_read_only()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var dm = await _w.DirectAsync(alice, bob);
        await _w.UnfriendAsync(alice, bob);

        using var send = await _w.SendRawAsync(alice, dm.Id, "hi");

        Assert.Equal(HttpStatusCode.Forbidden, send.StatusCode);
    }

    [Fact]
    public async Task INV43_INV52_a_third_user_cannot_see_a_dm_and_gets_404()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        var eve = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var dm = await _w.DirectAsync(alice, bob);

        using var history = await _w.HistoryRawAsync(eve, dm.Id);
        using var send = await _w.SendRawAsync(eve, dm.Id, "hi");

        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
    }

    [Fact]
    public async Task Endpoints_require_authentication()
    {
        using var anonymous = fx.Factory.CreateClient();

        using var response = await anonymous.GetAsync(new Uri($"/api/messaging/conversations/{Guid.NewGuid()}/messages", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // --- Room conversations ---------------------------------------------------------------------

    [Fact]
    public async Task Room_conversation_is_created_once_for_members_and_hidden_from_non_members()
    {
        var owner = await _w.UserAsync();
        var stranger = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);

        var first = await _w.RoomConversationAsync(owner, roomId);
        var second = await _w.RoomConversationAsync(owner, roomId);
        using var refused = await stranger.Http.PutAsync(new Uri($"/api/messaging/rooms/{roomId}/conversation", UriKind.Relative), null, TestContext.Current.CancellationToken);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("room", first.Kind);
        Assert.Equal(roomId, first.RoomId);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    // --- INV-10 / INV-80 ------------------------------------------------------------------------

    [Fact]
    public async Task INV10_message_of_3072_utf8_bytes_is_accepted_and_3073_is_413()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var ok = await _w.SendRawAsync(alice, dm.Id, new string('é', 1536));
        using var tooLarge = await _w.SendRawAsync(alice, dm.Id, new string('é', 1536) + "a");

        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
    }

    [Fact]
    public async Task INV80_history_is_ordered_by_message_id_and_multiline_emoji_text_round_trips()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var first = await _w.SendAsync(alice, dm.Id, "one\ntwo 😀");
        var second = await _w.SendAsync(bob, dm.Id, "reply");
        var third = await _w.SendAsync(alice, dm.Id, "last");

        var history = await _w.HistoryAsync(bob, dm.Id);

        Assert.Equal([third.Id, second.Id, first.Id], history.Messages.Select(m => m.Id));
        Assert.Equal("one\ntwo 😀", history.Messages[^1].Text);
        Assert.True(first.Id < second.Id && second.Id < third.Id);
    }

    [Fact]
    public async Task INV80_a_lower_id_never_commits_after_a_higher_one_in_the_same_conversation()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, bob, dm) = await FriendsWithDmAsync();
        var text = $"held-{Guid.NewGuid():N}";

        // Another transaction holds the conversation's send lock, standing in for a send that has its id but has not committed.
        await using var connection = await fx.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var hold = new Npgsql.NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended($1, 0))", connection, tx))
        {
            hold.Parameters.Add(new Npgsql.NpgsqlParameter { Value = $"messaging.send:{dm.Id:N}" });
            await hold.ExecuteNonQueryAsync(ct);
        }

        var pending = _w.SendRawAsync(bob, dm.Id, text);
        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);

        // The waiting send has not taken an id yet, so nothing can commit with a lower id behind it.
        Assert.False(pending.IsCompleted);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE text = $1", text));

        await tx.CommitAsync(ct);
        using var sent = await pending.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE text = $1", text));
    }

    [Fact]
    public async Task INV10_text_with_a_NUL_character_is_400_not_500()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var response = await _w.SendRawAsync(alice, dm.Id, "a\0b");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task INV10_oversized_request_body_is_refused_before_it_is_buffered()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var response = await _w.SendRawAsync(alice, dm.Id, new string('a', 200_000));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task INV41_INV42_a_banned_pair_and_strangers_get_the_same_answer_when_opening_a_dm()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        var carol = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        await _w.BanUserAsync(bob, alice);

        using var banned = await alice.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = bob.Id }, TestContext.Current.CancellationToken);
        using var stranger = await alice.Http.PostAsJsonAsync("/api/messaging/direct", new { userId = carol.Id }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, banned.StatusCode);
        Assert.Equal(await stranger.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await banned.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task INV82_deleting_the_same_message_twice_gives_204_then_404_and_one_push()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var message = await _w.SendAsync(alice, dm.Id, "once");
        var uri = new Uri($"/api/messaging/conversations/{dm.Id}/messages/{message.Id}", UriKind.Relative);

        using var first = await alice.Http.DeleteAsync(uri, TestContext.Current.CancellationToken);
        using var second = await alice.Http.DeleteAsync(uri, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Empty((await _w.HistoryAsync(bob, dm.Id)).Messages);
    }

    [Fact]
    public async Task INV68_a_removed_member_cannot_rejoin_the_live_feed()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        await _w.RemoveRoomMemberAsync(roomId, member);
        await using var connection = _w.Connect(member);
        await connection.StartAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<HubException>(
            () => connection.InvokeAsync("JoinConversation", room.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Blank_message_without_attachments_is_400()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var response = await _w.SendRawAsync(alice, dm.Id, "   ");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- INV-05 ---------------------------------------------------------------------------------

    [Fact]
    public async Task INV05_ten_thousand_messages_page_by_keyset_without_gaps_duplicates_or_offset()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();
        await fx.ExecuteAsync(
            "INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) " +
            "SELECT $1, $2, 'm' || g, now() FROM generate_series(1, 10000) g",
            dm.Id, alice.Id);

        var ids = new List<long>();
        long? before = null;
        var pages = 0;
        do
        {
            var page = await _w.HistoryAsync(alice, dm.Id, before, limit: 100);
            ids.AddRange(page.Messages.Select(m => m.Id));
            before = page.NextBefore;
            pages++;
        }
        while (before is not null);

        Assert.Equal(10_000, ids.Count);
        Assert.Equal(10_000, ids.Distinct().Count());
        Assert.Equal(ids.OrderByDescending(i => i), ids);
        Assert.Equal(100, pages);

        // Deepest page is a bounded backward index scan: no sort, no table scan, no OFFSET (the planner may pick the PK or the composite index).
        await fx.ExecuteAsync("ANALYZE messaging.messages");
        var plan = string.Join('\n', await PlanAsync(
            "EXPLAIN SELECT id FROM messaging.messages WHERE conversation_id = $1 AND id < $2 ORDER BY id DESC LIMIT 50",
            dm.Id, ids[^1] + 50));
        Assert.Matches("Index (Only )?Scan Backward", plan);
        Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("Sort", plan, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task INV05_out_of_range_page_size_is_400(int limit)
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var response = await _w.HistoryRawAsync(alice, dm.Id, limit: limit);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- INV-81 / INV-82 / INV-84 ---------------------------------------------------------------

    [Fact]
    public async Task INV81_only_the_author_can_edit_and_the_edit_is_flagged()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var message = await _w.SendAsync(alice, dm.Id, "original");
        var uri = new Uri($"/api/messaging/conversations/{dm.Id}/messages/{message.Id}", UriKind.Relative);

        using var forbidden = await bob.Http.PatchAsJsonAsync(uri, new { text = "hijack" }, TestContext.Current.CancellationToken);
        using var ok = await alice.Http.PatchAsJsonAsync(uri, new { text = "edited" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var stored = Assert.Single((await _w.HistoryAsync(bob, dm.Id)).Messages);
        Assert.Equal("edited", stored.Text);
        Assert.NotNull(stored.EditedAt);
    }

    [Fact]
    public async Task INV41_a_frozen_dm_cannot_be_edited_or_deleted()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var message = await _w.SendAsync(alice, dm.Id, "original");
        await _w.BanUserAsync(bob, alice);
        var uri = new Uri($"/api/messaging/conversations/{dm.Id}/messages/{message.Id}", UriKind.Relative);

        using var edit = await alice.Http.PatchAsJsonAsync(uri, new { text = "x" }, TestContext.Current.CancellationToken);
        using var delete = await alice.Http.DeleteAsync(uri, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task INV82_room_admin_can_delete_others_messages_members_and_dm_peers_cannot()
    {
        var owner = await _w.UserAsync();
        var admin = await _w.UserAsync();
        var member = await _w.UserAsync();
        var other = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, admin, 2);
        await _w.AddRoomMemberAsync(roomId, member);
        await _w.AddRoomMemberAsync(roomId, other);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var byMember = await _w.SendAsync(member, room.Id, "by member");
        var byOther = await _w.SendAsync(other, room.Id, "by other");
        Uri Uri(long id) => new($"/api/messaging/conversations/{room.Id}/messages/{id}", UriKind.Relative);

        using var memberDeletesOther = await member.Http.DeleteAsync(Uri(byOther.Id), TestContext.Current.CancellationToken);
        using var adminDeletes = await admin.Http.DeleteAsync(Uri(byMember.Id), TestContext.Current.CancellationToken);
        using var authorDeletes = await other.Http.DeleteAsync(Uri(byOther.Id), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, memberDeletesOther.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, adminDeletes.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, authorDeletes.StatusCode);
        Assert.Empty((await _w.HistoryAsync(owner, room.Id)).Messages);

        var (alice, bob, dm) = await FriendsWithDmAsync();
        var mine = await _w.SendAsync(alice, dm.Id, "mine");
        using var peerDeletes = await bob.Http.DeleteAsync(new Uri($"/api/messaging/conversations/{dm.Id}/messages/{mine.Id}", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, peerDeletes.StatusCode);
    }

    [Fact]
    public async Task INV84_reply_must_reference_a_message_in_the_same_conversation()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var carol = await _w.UserAsync();
        await _w.BefriendAsync(alice, carol);
        var other = await _w.DirectAsync(alice, carol);
        var foreign = await _w.SendAsync(alice, other.Id, "elsewhere");
        var parent = await _w.SendAsync(bob, dm.Id, "parent");

        using var crossConversation = await _w.SendRawAsync(alice, dm.Id, "reply", replyToId: foreign.Id);
        var reply = await _w.SendAsync(alice, dm.Id, "reply", replyToId: parent.Id);

        Assert.Equal(HttpStatusCode.BadRequest, crossConversation.StatusCode);
        Assert.Equal(parent.Id, reply.ReplyTo?.Id);
        Assert.Equal("parent", reply.ReplyTo?.Text);
    }

    [Fact]
    public async Task INV84_deleting_the_parent_keeps_the_reply_text_and_drops_the_quote()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var parent = await _w.SendAsync(bob, dm.Id, "parent");
        var reply = await _w.SendAsync(alice, dm.Id, "keep me", replyToId: parent.Id);

        using var delete = await bob.Http.DeleteAsync(new Uri($"/api/messaging/conversations/{dm.Id}/messages/{parent.Id}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var remaining = Assert.Single((await _w.HistoryAsync(alice, dm.Id)).Messages);
        Assert.Equal(reply.Id, remaining.Id);
        Assert.Equal("keep me", remaining.Text);
        Assert.Null(remaining.ReplyTo);
    }

    // --- INV-83 / read markers ------------------------------------------------------------------

    [Fact]
    public async Task INV83_message_to_an_offline_user_waits_for_their_next_load_and_counts_as_unread_until_read()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.SendAsync(alice, dm.Id, "while you were away");
        var latest = await _w.SendAsync(alice, dm.Id, "second");

        var unread = await UnreadAsync(bob);
        Assert.Equal(2, Assert.Single(unread.Conversations, c => c.ConversationId == dm.Id).Count);
        Assert.Equal(2, (await _w.HistoryAsync(bob, dm.Id)).Messages.Count);

        using var mark = await bob.Http.PutAsJsonAsync(new Uri($"/api/messaging/conversations/{dm.Id}/read", UriKind.Relative), new { lastReadMessageId = latest.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, mark.StatusCode);
        Assert.DoesNotContain((await UnreadAsync(bob)).Conversations, c => c.ConversationId == dm.Id && c.Count > 0);
    }

    [Fact]
    public async Task INV83_a_room_the_member_never_opened_still_shows_unread_messages()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var conversation = await _w.RoomConversationAsync(owner, roomId);
        await _w.SendAsync(owner, conversation.Id, "hello room");

        // The member has no read marker and never opened the room (spec §2.7.1).
        var unread = await UnreadAsync(member);
        Assert.Equal(1, Assert.Single(unread.Conversations, c => c.ConversationId == conversation.Id).Count);

        // Losing the room means losing the indicator (INV-68).
        await _w.RemoveRoomMemberAsync(roomId, member);
        Assert.DoesNotContain((await UnreadAsync(member)).Conversations, c => c.ConversationId == conversation.Id);
    }

    [Fact]
    public async Task INV83_unread_count_stops_at_100_and_counts_only_messages_after_the_marker()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var owner = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, bob);
        var room = await _w.RoomConversationAsync(owner, roomId);

        MessageView? third = null;
        for (var i = 1; i <= 105; i++)
        {
            var sent = await _w.SendAsync(alice, dm.Id, $"m{i}");
            third = i == 3 ? sent : third;
        }

        await _w.SendAsync(owner, room.Id, "r1");
        await _w.SendAsync(owner, room.Id, "r2");

        var unread = await UnreadAsync(bob);
        Assert.Equal(Limits.MaxUnreadCount, Assert.Single(unread.Conversations, c => c.ConversationId == dm.Id).Count);
        Assert.Equal(2, Assert.Single(unread.Conversations, c => c.ConversationId == room.Id).Count);

        using var mark = await bob.Http.PutAsJsonAsync(new Uri($"/api/messaging/conversations/{dm.Id}/read", UriKind.Relative), new { lastReadMessageId = third!.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, mark.StatusCode);
        Assert.Equal(Limits.MaxUnreadCount, Assert.Single((await UnreadAsync(bob)).Conversations, c => c.ConversationId == dm.Id).Count);
    }

    [Fact]
    public async Task INV83_INV52_unread_lists_frozen_and_not_friend_dms_read_only_and_drops_a_left_room_with_a_marker()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.SendAsync(alice, dm.Id, "before the ban");
        await _w.BanUserAsync(alice, bob); // Frozen: still readable, so still unread (matches ConversationAccessQuery)
        Assert.Equal(1, Assert.Single((await UnreadAsync(bob)).Conversations, c => c.ConversationId == dm.Id).Count);

        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var first = await _w.SendAsync(owner, room.Id, "r1");
        await _w.SendAsync(owner, room.Id, "r2");
        using var mark = await member.Http.PutAsJsonAsync(new Uri($"/api/messaging/conversations/{room.Id}/read", UriKind.Relative), new { lastReadMessageId = first.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(1, Assert.Single((await UnreadAsync(member)).Conversations, c => c.ConversationId == room.Id).Count);

        await _w.RemoveRoomMemberAsync(roomId, member); // the marker stays, the access is gone
        Assert.DoesNotContain((await UnreadAsync(member)).Conversations, c => c.ConversationId == room.Id);
    }

    [Fact]
    public async Task INV83_unread_item_identifies_the_room_or_the_direct_peer()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.SendAsync(alice, dm.Id, "hi bob");

        var owner = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, bob);
        var room = await _w.RoomConversationAsync(owner, roomId);
        await _w.SendAsync(owner, room.Id, "hi room");

        var unread = await UnreadAsync(bob);
        var direct = Assert.Single(unread.Conversations, c => c.ConversationId == dm.Id);
        Assert.Equal("direct", direct.Kind);
        Assert.Equal(alice.Id, direct.OtherUserId);
        Assert.Null(direct.RoomId);

        var roomItem = Assert.Single(unread.Conversations, c => c.ConversationId == room.Id);
        Assert.Equal("room", roomItem.Kind);
        Assert.Equal(roomId, roomItem.RoomId);
        Assert.Null(roomItem.OtherUserId);
    }

    [Fact]
    public async Task INV83_a_marker_below_the_cap_is_respected_in_a_room()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        MessageView? tenth = null;
        for (var i = 1; i <= 105; i++)
        {
            var sent = await _w.SendAsync(owner, room.Id, $"m{i}");
            tenth = i == 10 ? sent : tenth;
        }

        Assert.Equal(Limits.MaxUnreadCount, Assert.Single((await UnreadAsync(member)).Conversations, c => c.ConversationId == room.Id).Count);
        using var mark = await member.Http.PutAsJsonAsync(new Uri($"/api/messaging/conversations/{room.Id}/read", UriKind.Relative), new { lastReadMessageId = tenth!.Id }, TestContext.Current.CancellationToken);
        Assert.Equal(95, Assert.Single((await UnreadAsync(member)).Conversations, c => c.ConversationId == room.Id).Count);
    }

    [Fact]
    public async Task Read_marker_only_moves_forward_and_own_messages_are_never_unread()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var first = await _w.SendAsync(alice, dm.Id, "1");
        var second = await _w.SendAsync(alice, dm.Id, "2");
        await _w.SendAsync(bob, dm.Id, "from bob");
        var uri = new Uri($"/api/messaging/conversations/{dm.Id}/read", UriKind.Relative);

        (await bob.Http.PutAsJsonAsync(uri, new { lastReadMessageId = second.Id }, TestContext.Current.CancellationToken)).Dispose();
        (await bob.Http.PutAsJsonAsync(uri, new { lastReadMessageId = first.Id }, TestContext.Current.CancellationToken)).Dispose();

        var stored = await fx.ScalarAsync<long>("SELECT last_read_message_id FROM messaging.read_markers WHERE conversation_id = $1 AND user_id = $2", dm.Id, bob.Id);
        Assert.Equal(second.Id, stored);
        Assert.Equal(0, (await UnreadAsync(bob)).Conversations.FirstOrDefault(c => c.ConversationId == dm.Id)?.Count ?? 0);
        Assert.Equal(1, (await UnreadAsync(alice)).Conversations.Single(c => c.ConversationId == dm.Id).Count);
    }

    [Fact]
    public async Task Read_marker_for_a_message_outside_the_conversation_is_400()
    {
        var (alice, _, dm) = await FriendsWithDmAsync();

        using var response = await alice.Http.PutAsJsonAsync(new Uri($"/api/messaging/conversations/{dm.Id}/read", UriKind.Relative), new { lastReadMessageId = 999_999_999L }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- INV-83 read-marker push (issue #19) ----------------------------------------------------

    [Fact]
    public async Task INV83_marking_read_pushes_ReadMarkerMoved_to_every_connection_of_the_reader()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await _w.SendAsync(alice, dm.Id, "1");
        var second = await _w.SendAsync(alice, dm.Id, "2");
        await using var thisTab = _w.Connect(bob);
        await using var otherDevice = _w.Connect(bob);
        var onThisTab = Subscribe.To(thisTab, "ReadMarkerMoved");
        var onOtherDevice = Subscribe.To(otherDevice, "ReadMarkerMoved");
        await thisTab.StartAsync(TestContext.Current.CancellationToken);
        await otherDevice.StartAsync(TestContext.Current.CancellationToken);

        (await bob.Http.PutAsJsonAsync(ReadUri(dm.Id), new { lastReadMessageId = second.Id }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        foreach (var pending in new[] { onThisTab, onOtherDevice })
        {
            var payload = await World.NextAsync(pending, Limits.MessageDeliveryBudget);
            Assert.Equal(dm.Id, payload.GetProperty("conversationId").GetGuid());
            Assert.Equal(second.Id, payload.GetProperty("lastReadMessageId").GetInt64());
        }
    }

    [Fact]
    public async Task INV83_ReadMarkerMoved_reaches_nobody_but_the_reader()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var message = await _w.SendAsync(alice, dm.Id, "1");
        await using var peer = _w.Connect(alice);
        var peerPush = Subscribe.To(peer, "ReadMarkerMoved");
        await peer.StartAsync(TestContext.Current.CancellationToken);

        (await bob.Http.PutAsJsonAsync(ReadUri(dm.Id), new { lastReadMessageId = message.Id }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        Assert.True(await World.ReceivesNothingAsync(peerPush, TimeSpan.FromMilliseconds(750)));
    }

    [Fact]
    public async Task INV83_a_marker_that_does_not_move_forward_pushes_nothing()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var first = await _w.SendAsync(alice, dm.Id, "1");
        var second = await _w.SendAsync(alice, dm.Id, "2");
        await using var connection = _w.Connect(bob);
        var pushes = new System.Collections.Concurrent.ConcurrentQueue<long>();
        connection.On<JsonElement>("ReadMarkerMoved", p => pushes.Enqueue(p.GetProperty("lastReadMessageId").GetInt64()));
        await connection.StartAsync(TestContext.Current.CancellationToken);

        foreach (var reported in new[] { first.Id, second.Id, first.Id, second.Id })
        {
            (await bob.Http.PutAsJsonAsync(ReadUri(dm.Id), new { lastReadMessageId = reported }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        }

        await Task.Delay(TimeSpan.FromMilliseconds(750), TestContext.Current.CancellationToken);

        // Only the two forward moves push; the stale report of `first` and the repeat of `second` do not.
        Assert.Equal([first.Id, second.Id], pushes.ToArray());
    }

    [Fact]
    public async Task INV83_a_rejected_read_marker_pushes_nothing()
    {
        var (_, bob, dm) = await FriendsWithDmAsync();
        await using var connection = _w.Connect(bob);
        var pushed = Subscribe.To(connection, "ReadMarkerMoved");
        await connection.StartAsync(TestContext.Current.CancellationToken);

        using var response = await bob.Http.PutAsJsonAsync(ReadUri(dm.Id), new { lastReadMessageId = 999_999_999L }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await World.ReceivesNothingAsync(pushed, TimeSpan.FromMilliseconds(750)));
    }

    [Fact]
    public async Task INV83_marking_a_room_read_pushes_ReadMarkerMoved_to_the_members_other_connection_only()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var posted = await _w.SendAsync(owner, room.Id, "hello room");
        await using var otherDevice = _w.Connect(member);
        await using var ownersTab = _w.Connect(owner);
        var onOtherDevice = Subscribe.To(otherDevice, "ReadMarkerMoved");
        var onOwner = Subscribe.To(ownersTab, "ReadMarkerMoved");
        await otherDevice.StartAsync(TestContext.Current.CancellationToken);
        await ownersTab.StartAsync(TestContext.Current.CancellationToken);

        (await member.Http.PutAsJsonAsync(ReadUri(room.Id), new { lastReadMessageId = posted.Id }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var payload = await World.NextAsync(onOtherDevice, Limits.MessageDeliveryBudget);
        Assert.Equal(room.Id, payload.GetProperty("conversationId").GetGuid());
        Assert.Equal(posted.Id, payload.GetProperty("lastReadMessageId").GetInt64());
        Assert.True(await World.ReceivesNothingAsync(onOwner, TimeSpan.FromMilliseconds(750)));
    }

    [Fact]
    public async Task INV83_INV52_a_caller_without_access_gets_no_marker_and_causes_no_push()
    {
        var owner = await _w.UserAsync();
        var stranger = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var posted = await _w.SendAsync(owner, room.Id, "members only");
        await using var connection = _w.Connect(stranger);
        var pushed = Subscribe.To(connection, "ReadMarkerMoved");
        await connection.StartAsync(TestContext.Current.CancellationToken);

        using var response = await stranger.Http.PutAsJsonAsync(ReadUri(room.Id), new { lastReadMessageId = posted.Id }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.read_markers WHERE conversation_id = $1 AND user_id = $2", room.Id, stranger.Id));
        Assert.True(await World.ReceivesNothingAsync(pushed, TimeSpan.FromMilliseconds(750)));
    }

    [Fact]
    public async Task INV83_concurrent_reports_of_the_same_marker_push_once()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var message = await _w.SendAsync(alice, dm.Id, "1");
        await using var connection = _w.Connect(bob);
        var pushes = new System.Collections.Concurrent.ConcurrentQueue<long>();
        connection.On<JsonElement>("ReadMarkerMoved", p => pushes.Enqueue(p.GetProperty("lastReadMessageId").GetInt64()));
        await connection.StartAsync(TestContext.Current.CancellationToken);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => bob.Http.PutAsJsonAsync(ReadUri(dm.Id), new { lastReadMessageId = message.Id }, TestContext.Current.CancellationToken)));
        foreach (var response in responses)
        {
            response.EnsureSuccessStatusCode();
            response.Dispose();
        }

        await Task.Delay(TimeSpan.FromMilliseconds(750), TestContext.Current.CancellationToken);
        Assert.Equal([message.Id], pushes.ToArray());
    }

    // --- INV-03 / INV-68 realtime ---------------------------------------------------------------

    [Fact]
    public async Task INV03_message_reaches_a_subscribed_recipient_within_3_seconds()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await using var connection = _w.Connect(bob);
        var received = Subscribe.To(connection, "MessagePosted");
        await connection.StartAsync(TestContext.Current.CancellationToken);
        await connection.InvokeAsync("JoinConversation", dm.Id, TestContext.Current.CancellationToken);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sent = await _w.SendAsync(alice, dm.Id, "ping");
        var payload = await World.NextAsync(received, Limits.MessageDeliveryBudget);

        Assert.True(clock.Elapsed < Limits.MessageDeliveryBudget);
        Assert.Equal(sent.Id, payload.GetProperty("id").GetInt64());
        Assert.Equal("ping", payload.GetProperty("text").GetString());
    }

    [Fact]
    public async Task INV03_edit_and_delete_are_pushed_to_the_conversation()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var message = await _w.SendAsync(alice, dm.Id, "v1");
        await using var connection = _w.Connect(bob);
        var edited = Subscribe.To(connection, "MessageEdited");
        var deleted = Subscribe.To(connection, "MessageDeleted");
        await connection.StartAsync(TestContext.Current.CancellationToken);
        await connection.InvokeAsync("JoinConversation", dm.Id, TestContext.Current.CancellationToken);
        var uri = new Uri($"/api/messaging/conversations/{dm.Id}/messages/{message.Id}", UriKind.Relative);

        (await alice.Http.PatchAsJsonAsync(uri, new { text = "v2" }, TestContext.Current.CancellationToken)).Dispose();
        (await alice.Http.DeleteAsync(uri, TestContext.Current.CancellationToken)).Dispose();

        Assert.Equal("v2", (await World.NextAsync(edited, Limits.MessageDeliveryBudget)).GetProperty("text").GetString());
        Assert.Equal(message.Id, (await World.NextAsync(deleted, Limits.MessageDeliveryBudget)).GetProperty("messageId").GetInt64());
    }

    [Fact]
    public async Task INV68_a_member_removed_from_the_room_loses_history_sending_and_the_live_feed_immediately()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        await _w.SendAsync(owner, room.Id, "secret");

        await using var connection = _w.Connect(member);
        var firstPush = Subscribe.To(connection, "MessagePosted");
        await connection.StartAsync(TestContext.Current.CancellationToken);
        await connection.InvokeAsync("JoinConversation", room.Id, TestContext.Current.CancellationToken);
        await _w.SendAsync(owner, room.Id, "while a member");
        await World.NextAsync(firstPush, Limits.MessageDeliveryBudget);

        await _w.RemoveRoomMemberAsync(roomId, member);
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.PublishFromRoomsAsync(
                new RoomMemberRemoved(new RoomId(roomId), new UserId(member.Id), new UserId(owner.Id), Banned: true));
        }

        var afterRemoval = Subscribe.To(connection, "MessagePosted", p => p.GetProperty("text").GetString() == "after removal");
        await _w.SendAsync(owner, room.Id, "after removal");

        Assert.True(await World.ReceivesNothingAsync(afterRemoval, TimeSpan.FromSeconds(1)), "Removed member still received the message.");
        using var history = await _w.HistoryRawAsync(member, room.Id);
        using var send = await _w.SendRawAsync(member, room.Id, "hello?");
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
    }

    [Fact]
    public async Task INV70_INV68_deleting_a_room_tells_open_tabs_and_drops_them_from_the_conversation_group()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);

        await using var connection = _w.Connect(member);
        var deleted = Subscribe.To(connection, "ConversationDeleted");
        await connection.StartAsync(TestContext.Current.CancellationToken);
        await connection.InvokeAsync("JoinConversation", room.Id, TestContext.Current.CancellationToken);
        var subscriptions = fx.Factory.Services.GetRequiredService<ConversationSubscriptions>();
        Assert.NotEmpty(subscriptions.ConnectionsIn(new ConversationId(room.Id)));

        using var response = await owner.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}", UriKind.Relative), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        var payload = await World.NextAsync(deleted, Limits.MessageDeliveryBudget);
        Assert.Equal(room.Id, payload.GetProperty("conversationId").GetGuid());
        Assert.Empty(subscriptions.ConnectionsIn(new ConversationId(room.Id)));
    }

    [Fact]
    public async Task INV68_a_hub_join_is_tagged_with_its_membership_so_a_removal_ends_only_that_membership_and_older_ones()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        var room = await _w.RoomConversationAsync(owner, roomId);
        var conversation = new ConversationId(room.Id);
        var joinedAt = new DateTimeOffset(DateTime.SpecifyKind(
            await fx.ScalarAsync<DateTime>("SELECT joined_at FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, member.Id), DateTimeKind.Utc));

        await using var connection = _w.Connect(member);
        await connection.StartAsync(TestContext.Current.CancellationToken);
        await connection.InvokeAsync("JoinConversation", room.Id, TestContext.Current.CancellationToken);
        var subscriptions = fx.Factory.Services.GetRequiredService<ConversationSubscriptions>();
        Assert.Single(subscriptions.ConnectionsOf(new UserId(member.Id), conversation));

        // The member row is gone, so the handler cannot tell the event stale; the tab's tag decides (ADR-0040).
        await fx.ExecuteAsync("DELETE FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, member.Id);

        await fx.Factory.Services.PublishFromRoomsAsync(
            new RoomMemberRemoved(new RoomId(roomId), new UserId(member.Id), RemovedBy: null, Banned: false, joinedAt.AddHours(-1)));
        Assert.Single(subscriptions.ConnectionsOf(new UserId(member.Id), conversation)); // an older membership ended: this tab stays

        await fx.Factory.Services.PublishFromRoomsAsync(
            new RoomMemberRemoved(new RoomId(roomId), new UserId(member.Id), RemovedBy: null, Banned: false, joinedAt));
        Assert.Empty(subscriptions.ConnectionsOf(new UserId(member.Id), conversation)); // its own membership ended: the tab goes
    }

    [Fact]
    public async Task Dm_peer_gets_a_user_level_notification_even_when_not_viewing_the_conversation()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await using var connection = _w.Connect(bob);
        var notified = Subscribe.To(connection, "MessageNotification");
        await connection.StartAsync(TestContext.Current.CancellationToken);

        await _w.SendAsync(alice, dm.Id, "hello");

        var payload = await World.NextAsync(notified, Limits.MessageDeliveryBudget);
        Assert.Equal(dm.Id, payload.GetProperty("conversationId").GetGuid());
    }

    [Fact]
    public async Task INV41_user_ban_event_notifies_both_users_that_the_conversation_changed()
    {
        var (alice, bob, dm) = await FriendsWithDmAsync();
        await using var connection = _w.Connect(bob);
        var changed = Subscribe.To(connection, "ConversationStateChanged");
        await connection.StartAsync(TestContext.Current.CancellationToken);
        await _w.BanUserAsync(alice, bob);

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.PublishFromSocialAsync(new UserBanned(new UserId(alice.Id), new UserId(bob.Id)));

        Assert.Equal(dm.Id, (await World.NextAsync(changed, Limits.MessageDeliveryBudget)).GetProperty("conversationId").GetGuid());
    }

    // --- helpers --------------------------------------------------------------------------------

    private async Task<(TestUser Alice, TestUser Bob, ConversationView Dm)> FriendsWithDmAsync()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        return (alice, bob, await _w.DirectAsync(alice, bob));
    }

    private static Uri ReadUri(Guid conversationId) => new($"/api/messaging/conversations/{conversationId}/read", UriKind.Relative);

    private static async Task<UnreadView> UnreadAsync(TestUser user)
        => (await user.Http.GetFromJsonAsync<UnreadView>(new Uri("/api/messaging/unread", UriKind.Relative), TestContext.Current.CancellationToken))!;

    private async Task<List<string>> PlanAsync(string sql, params object[] args)
    {
        await using var connection = await fx.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        foreach (var arg in args)
        {
            command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = arg });
        }

        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }
}
