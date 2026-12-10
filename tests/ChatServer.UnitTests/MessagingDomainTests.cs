using ChatServer.Modules.Messaging.Domain;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.UnitTests;

/// <summary>Messaging domain rules: INV-10, INV-43, INV-52, INV-81, INV-82 and keyset page bounds (INV-05).</summary>
public sealed class MessagingDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // --- INV-10 -----------------------------------------------------------------------------

    [Fact]
    public void INV10_text_of_exactly_3072_bytes_is_accepted_and_3073_is_too_large()
    {
        var atLimit = new string('é', 1536); // 2 bytes each in UTF-8
        Assert.IsType<Ok<string?>>(MessageText.Validate(atLimit, hasAttachments: false).Value);

        var over = MessageText.Validate(atLimit + "a", hasAttachments: false);
        var fail = Assert.IsType<Fail>(over.Value);
        var tooLarge = Assert.IsType<TooLargeError>(fail.Error.Value);
        Assert.Equal(Limits.MaxMessageTextBytes, tooLarge.LimitBytes);
    }

    [Fact]
    public void INV10_limit_is_measured_in_bytes_not_characters()
    {
        // 1,100 emoji are 1,100 UTF-16 pairs but 4,400 UTF-8 bytes.
        var emoji = string.Concat(Enumerable.Repeat("😀", 1100));
        Assert.True(emoji.Length < Limits.MaxMessageTextBytes);

        Assert.IsType<Fail>(MessageText.Validate(emoji, hasAttachments: false).Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void Blank_text_without_attachments_is_rejected_but_allowed_with_them(string? text)
    {
        Assert.IsType<Fail>(MessageText.Validate(text, hasAttachments: false).Value);
        Assert.IsType<Ok<string?>>(MessageText.Validate(text, hasAttachments: true).Value);
    }

    [Fact]
    public void INV10_text_containing_NUL_is_a_validation_error_not_a_database_failure()
        => Assert.IsType<Fail>(MessageText.Validate("a\0b", hasAttachments: false).Value);

    [Fact]
    public void Multiline_text_is_preserved_verbatim()
    {
        var result = MessageText.Validate("line one\nline two", hasAttachments: false);

        Assert.Equal("line one\nline two", Assert.IsType<Ok<string?>>(result.Value).Value);
    }

    // --- INV-43 -----------------------------------------------------------------------------

    [Fact]
    public void INV43_direct_conversation_stores_the_canonical_ordered_pair()
    {
        var a = new Guid("00000000-0000-0000-0000-000000000002");
        var b = new Guid("00000000-0000-0000-0000-000000000001");

        var ok = Assert.IsType<Ok<Conversation>>(Conversation.CreateDirect(a, b, Now).Value);

        Assert.Equal(b, ok.Value.DirectUserLowId);
        Assert.Equal(a, ok.Value.DirectUserHighId);
        Assert.Equal(ConversationKind.Direct, ok.Value.Kind);
        Assert.Null(ok.Value.RoomId);
    }

    [Fact]
    public void INV43_direct_conversation_with_yourself_is_rejected()
    {
        var me = Guid.CreateVersion7();

        Assert.IsType<Fail>(Conversation.CreateDirect(me, me, Now).Value);
    }

    // --- INV-81 -----------------------------------------------------------------------------

    [Fact]
    public void INV81_only_the_author_can_edit_and_editing_sets_edited_at()
    {
        var author = Guid.CreateVersion7();
        var message = NewMessage(author, "hello");

        var stranger = message.Edit(Guid.CreateVersion7(), "hacked", hasAttachments: false, Now);
        Assert.IsType<ForbiddenError>(Assert.IsType<Fail>(stranger.Value).Error.Value);
        Assert.Equal("hello", message.Text);
        Assert.Null(message.EditedAt);

        var edited = message.Edit(author, "hello again", hasAttachments: false, Now.AddMinutes(1));
        Assert.IsType<Ok<Unit>>(edited.Value);
        Assert.Equal("hello again", message.Text);
        Assert.Equal(Now.AddMinutes(1), message.EditedAt);
    }

    [Fact]
    public void INV10_edit_enforces_the_same_byte_limit()
    {
        var author = Guid.CreateVersion7();
        var message = NewMessage(author, "hello");

        var result = message.Edit(author, new string('a', Limits.MaxMessageTextBytes + 1), hasAttachments: false, Now);

        Assert.IsType<TooLargeError>(Assert.IsType<Fail>(result.Value).Error.Value);
        Assert.Equal("hello", message.Text);
    }

    // --- INV-82 -----------------------------------------------------------------------------

    [Theory]
    [InlineData(true, RoomRole.Member, true, true)]
    [InlineData(true, RoomRole.Member, false, false)]
    [InlineData(true, RoomRole.Admin, false, true)]
    [InlineData(true, RoomRole.Owner, false, true)]
    [InlineData(true, RoomRole.None, false, false)]
    [InlineData(false, RoomRole.None, true, true)]
    [InlineData(false, RoomRole.None, false, false)]
    [InlineData(false, RoomRole.Admin, false, false)] // DMs have no admins
    [InlineData(false, RoomRole.Owner, false, false)]
    public void INV82_delete_by_author_or_by_room_admin_in_room_chats_only(
        bool isRoom, RoomRole role, bool isAuthor, bool allowed)
    {
        var author = Guid.CreateVersion7();
        var actor = isAuthor ? author : Guid.CreateVersion7();
        var kind = isRoom ? ConversationKind.Room : ConversationKind.Direct;

        var result = MessagePolicy.AuthorizeDelete(actor, author, kind, role);

        Assert.Equal(allowed, result.Value is Ok<Unit>);
    }

    [Fact]
    public void INV82_unknown_conversation_kind_denies_delete()
    {
        var result = MessagePolicy.AuthorizeDelete(
            Guid.CreateVersion7(), Guid.CreateVersion7(), (ConversationKind)99, RoomRole.Owner);

        Assert.IsType<Fail>(result.Value);
    }

    // --- INV-52 / INV-41 --------------------------------------------------------------------

    [Fact]
    public void INV52_denied_access_hides_the_conversation_as_not_found()
    {
        Assert.IsType<NotFoundError>(Assert.IsType<Fail>(AccessRules.RequireRead(ConversationAccess.Denied).Value).Error.Value);
        Assert.IsType<NotFoundError>(Assert.IsType<Fail>(AccessRules.RequireWrite(ConversationAccess.Denied).Value).Error.Value);
        Assert.IsType<NotFoundError>(Assert.IsType<Fail>(AccessRules.RequireWrite(default).Value).Error.Value);
        Assert.IsType<NotFoundError>(Assert.IsType<Fail>(AccessRules.RequireRead((ConversationAccess)42).Value).Error.Value);
    }

    [Fact]
    public void INV41_read_only_conversation_can_be_read_but_not_written()
    {
        Assert.IsType<Ok<Unit>>(AccessRules.RequireRead(ConversationAccess.ReadOnly).Value);

        var write = AccessRules.RequireWrite(ConversationAccess.ReadOnly);
        var forbidden = Assert.IsType<ForbiddenError>(Assert.IsType<Fail>(write.Value).Error.Value);
        Assert.Equal("conversation_read_only", forbidden.Code);

        Assert.IsType<Ok<Unit>>(AccessRules.RequireWrite(ConversationAccess.ReadWrite).Value);
    }

    // --- INV-05 -----------------------------------------------------------------------------

    [Theory]
    [InlineData(null, null, 50)]
    [InlineData(null, 1, 1)]
    [InlineData(123L, 100, 100)]
    public void INV05_history_page_defaults_and_bounds(long? before, int? limit, int expected)
    {
        var page = Assert.IsType<Ok<HistoryPage>>(HistoryPage.Create(before, limit).Value);

        Assert.Equal(expected, page.Value.Limit);
        Assert.Equal(before, page.Value.Before);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(null, 101)]
    [InlineData(null, -5)]
    [InlineData(0L, 10)]
    [InlineData(-1L, 10)]
    public void INV05_history_page_rejects_out_of_range_input(long? before, int? limit)
        => Assert.IsType<Fail>(HistoryPage.Create(before, limit).Value);

    private static Message NewMessage(Guid author, string text)
        => new() { ConversationId = Guid.CreateVersion7(), AuthorId = author, Text = text, CreatedAt = Now };
}
