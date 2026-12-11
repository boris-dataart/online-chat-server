using System.Collections.Concurrent;
using System.Text.Json;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.SignalR.Client;

namespace ChatServer.IntegrationTests;

/// <summary>
/// Issue #21 / ADR-0032: a member who is not viewing a room is told, within the batch window plus delivery, that the room's unread
/// count changed. One push per member per window however many messages arrive; none to a viewer, a removed member or a stranger.
/// The push says only "re-read unread" and names the conversation (INV-52, INV-68).
/// </summary>
public sealed class RoomUnreadPushTests : IAsyncLifetime
{
    private const string EventName = "UnreadChanged";
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(700);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly World _w;
    private readonly List<Watcher> _watchers = [];

    public RoomUnreadPushTests(ChatServerFixture fx) => _w = new World(fx);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var watcher in _watchers)
        {
            await watcher.DisposeAsync();
        }
    }

    [Fact]
    public async Task INV03_INV83_a_member_who_is_not_viewing_the_room_gets_the_push_within_the_delivery_budget()
    {
        var (author, member, conversation) = await RoomOfTwoAsync();
        var onMember = await WatchAsync(member);
        var sent = DateTime.UtcNow;

        await _w.SendAsync(author, conversation, "hello");

        var push = await onMember.NextAsync();
        Assert.Equal(conversation, push.GetProperty("conversationId").GetGuid());
        Assert.True(DateTime.UtcNow - sent < Limits.MessageDeliveryBudget, "The push missed the 3 s budget (INV-03).");
    }

    [Fact]
    public async Task INV83_a_burst_of_messages_is_one_push_per_window_not_one_per_message()
    {
        var (author, member, conversation) = await RoomOfTwoAsync();
        var onMember = await WatchAsync(member);

        for (var i = 0; i < 6; i++)
        {
            await _w.SendAsync(author, conversation, $"burst {i}");
        }

        await onMember.NextAsync();
        await Task.Delay(Quiet, Ct);
        // The window opens at the first message and closes about a second later, so a slow runner can split a burst in two,
        // never into six.
        Assert.InRange(onMember.Count, 0, 1);
    }

    [Fact]
    public async Task INV83_sending_for_longer_than_a_window_pushes_again_after_the_window()
    {
        var (author, member, conversation) = await RoomOfTwoAsync();
        var onMember = await WatchAsync(member);

        await _w.SendAsync(author, conversation, "first");
        await onMember.NextAsync();
        await _w.SendAsync(author, conversation, "second");

        Assert.Equal(conversation, (await onMember.NextAsync()).GetProperty("conversationId").GetGuid());
    }

    [Fact]
    public async Task INV68_a_member_viewing_the_room_gets_no_extra_push()
    {
        var (author, viewer, conversation) = await RoomOfTwoAsync();
        var other = await _w.UserAsync();
        await _w.AddRoomMemberAsync(RoomOf(conversation), other);
        var onViewer = await WatchAsync(viewer);
        await onViewer.Connection.InvokeAsync("JoinConversation", conversation, Ct);
        var onOther = await WatchAsync(other);

        await _w.SendAsync(author, conversation, "hi");

        await onOther.NextAsync(); // the flush happened: the viewer would have been told with it
        await onViewer.AssertQuietAsync(Quiet);
    }

    [Fact]
    public async Task INV03_INV83_a_user_viewing_the_room_in_one_tab_is_still_pushed_to_in_their_other_tab()
    {
        var (author, member, conversation) = await RoomOfTwoAsync();
        var viewingTab = await WatchAsync(member);
        await viewingTab.Connection.InvokeAsync("JoinConversation", conversation, Ct);
        var otherTab = await WatchAsync(member); // a hidden tab, a window on another desktop, or a phone

        await _w.SendAsync(author, conversation, "hi");

        Assert.Equal(conversation, (await otherTab.NextAsync()).GetProperty("conversationId").GetGuid());
        await viewingTab.AssertQuietAsync(Quiet);
    }

    [Fact]
    public async Task INV68_a_member_who_left_the_viewed_room_is_pushed_to_again()
    {
        var (author, member, conversation) = await RoomOfTwoAsync();
        var onMember = await WatchAsync(member);
        await onMember.Connection.InvokeAsync("JoinConversation", conversation, Ct);
        await onMember.Connection.InvokeAsync("LeaveConversation", conversation, Ct);

        await _w.SendAsync(author, conversation, "hi");

        Assert.Equal(conversation, (await onMember.NextAsync()).GetProperty("conversationId").GetGuid());
    }

    [Fact]
    public async Task INV68_INV52_a_member_removed_from_the_room_gets_no_push()
    {
        var (author, kicked, conversation) = await RoomOfTwoAsync();
        var stayer = await _w.UserAsync();
        var roomId = RoomOf(conversation);
        await _w.AddRoomMemberAsync(roomId, stayer);
        (await author.Http.DeleteAsync(new Uri($"/api/rooms/{roomId}/members/{kicked.Id}", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
        var onKicked = await WatchAsync(kicked);
        var onStayer = await WatchAsync(stayer);

        await _w.SendAsync(author, conversation, "after the ban");

        await onStayer.NextAsync();
        await onKicked.AssertQuietAsync(Quiet);
    }

    [Fact]
    public async Task INV68_INV52_a_member_who_left_the_room_gets_no_push()
    {
        var (author, leaver, conversation) = await RoomOfTwoAsync();
        var stayer = await _w.UserAsync();
        var roomId = RoomOf(conversation);
        await _w.AddRoomMemberAsync(roomId, stayer);
        (await leaver.Http.PostAsync(new Uri($"/api/rooms/{roomId}/leave", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        var onLeaver = await WatchAsync(leaver);
        var onStayer = await WatchAsync(stayer);

        await _w.SendAsync(author, conversation, "after leaving");

        await onStayer.NextAsync();
        await onLeaver.AssertQuietAsync(Quiet);
    }

    [Fact]
    public async Task INV52_a_user_who_is_not_a_member_gets_no_push()
    {
        var (author, _, conversation) = await RoomOfTwoAsync();
        var member = await _w.UserAsync();
        await _w.AddRoomMemberAsync(RoomOf(conversation), member);
        var stranger = await _w.UserAsync();
        var onStranger = await WatchAsync(stranger);
        var onMember = await WatchAsync(member);

        await _w.SendAsync(author, conversation, "private talk");

        await onMember.NextAsync();
        await onStranger.AssertQuietAsync(Quiet);
    }

    [Fact]
    public async Task INV83_a_personal_chat_message_sends_no_room_push()
    {
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var direct = await _w.DirectAsync(alice, bob);
        var onBob = await WatchAsync(bob);

        await _w.SendAsync(alice, direct.Id, "psst");

        await onBob.AssertQuietAsync(TimeSpan.FromSeconds(1.6));
    }

    private readonly ConcurrentDictionary<Guid, Guid> _rooms = new();

    private Guid RoomOf(Guid conversation) => _rooms[conversation];

    private async Task<(TestUser Author, TestUser Member, Guid Conversation)> RoomOfTwoAsync()
    {
        var author = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(author);
        await _w.AddRoomMemberAsync(roomId, member);
        var conversation = (await _w.RoomConversationAsync(author, roomId)).Id;
        _rooms[conversation] = roomId;
        return (author, member, conversation);
    }

    private async Task<Watcher> WatchAsync(TestUser user)
    {
        var watcher = new Watcher(_w.Connect(user));
        _watchers.Add(watcher);
        await watcher.Connection.StartAsync(Ct);
        return watcher;
    }

    /// <summary>One hub connection that records every <c>UnreadChanged</c> payload.</summary>
    private sealed class Watcher : IAsyncDisposable
    {
        private readonly ConcurrentQueue<JsonElement> _received = new();

        public Watcher(HubConnection connection)
        {
            Connection = connection;
            connection.On<JsonElement>(EventName, payload => _received.Enqueue(payload));
        }

        public HubConnection Connection { get; }

        public int Count => _received.Count;

        public async Task<JsonElement> NextAsync()
        {
            var until = DateTime.UtcNow + Limits.MessageDeliveryBudget;
            JsonElement payload;
            while (!_received.TryDequeue(out payload))
            {
                Assert.True(DateTime.UtcNow < until, $"No {EventName} within {Limits.MessageDeliveryBudget.TotalSeconds:0.#} s.");
                await Task.Delay(20, Ct);
            }

            return payload;
        }

        public async Task AssertQuietAsync(TimeSpan window)
        {
            await Task.Delay(window, Ct);
            Assert.True(_received.IsEmpty, $"A {EventName} arrived that should not have.");
        }

        public ValueTask DisposeAsync() => Connection.DisposeAsync();
    }
}
