using ChatServer.Modules.Messaging.Application;
using ChatServer.Shared.Primitives;

namespace ChatServer.UnitTests;

/// <summary>
/// Issue #21 / ADR-0032: a room message marks its conversation, and a marked conversation is pushed once per window,
/// however many messages arrive in it (INV-83, INV-03). The coalescer holds only ids; it decides nothing about access.
/// </summary>
public sealed class UnreadPushCoalescerTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private UnreadPushCoalescer Create() => new(_clock, Window);

    [Fact]
    public void INV83_nothing_is_due_before_the_window_has_passed()
    {
        var coalescer = Create();
        coalescer.Mark(ConversationId.New(), RoomId.New());

        _clock.Advance(Window - TimeSpan.FromMilliseconds(1));

        Assert.Empty(coalescer.TakeDue());
    }

    [Fact]
    public void INV83_a_burst_of_messages_in_one_room_is_one_marker()
    {
        var coalescer = Create();
        var conversation = ConversationId.New();
        var room = RoomId.New();
        for (var i = 0; i < 50; i++)
        {
            coalescer.Mark(conversation, room);
            _clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        _clock.Advance(Window);
        var due = coalescer.TakeDue();

        Assert.Equal([new DueRoomUnread(conversation, room)], due);
        Assert.Empty(coalescer.TakeDue());
    }

    [Fact]
    public void INV83_a_message_after_a_flush_opens_the_next_window_and_sustained_sending_costs_one_marker_per_window()
    {
        var coalescer = Create();
        var conversation = ConversationId.New();
        var room = RoomId.New();
        var flushes = 0;

        for (var tick = 0; tick < 100; tick++) // 10 s of one message per 100 ms
        {
            coalescer.Mark(conversation, room);
            _clock.Advance(TimeSpan.FromMilliseconds(100));
            flushes += coalescer.TakeDue().Count;
        }

        Assert.InRange(flushes, 9, 10);
    }

    [Fact]
    public void INV83_rooms_are_independent()
    {
        var coalescer = Create();
        var (c1, r1) = (ConversationId.New(), RoomId.New());
        var (c2, r2) = (ConversationId.New(), RoomId.New());
        coalescer.Mark(c1, r1);
        _clock.Advance(TimeSpan.FromMilliseconds(600));
        coalescer.Mark(c2, r2);
        _clock.Advance(TimeSpan.FromMilliseconds(600));

        Assert.Equal([new DueRoomUnread(c1, r1)], coalescer.TakeDue());

        _clock.Advance(TimeSpan.FromMilliseconds(600));
        Assert.Equal([new DueRoomUnread(c2, r2)], coalescer.TakeDue());
    }

    [Fact]
    public void INV83_a_taken_marker_is_forgotten_so_a_lost_push_is_never_retried_by_the_coalescer()
    {
        // The push is a hint; the 30 s refresh repairs a lost one (ADR-0032). TakeDue removes the marker whatever happens next
        // (the service's behaviour on a failing push is in RoomUnreadPushServiceTests).
        var coalescer = Create();
        coalescer.Mark(ConversationId.New(), RoomId.New());
        _clock.Advance(Window);

        Assert.Single(coalescer.TakeDue());
        _clock.Advance(Window * 10);
        Assert.Empty(coalescer.TakeDue());
    }
}
