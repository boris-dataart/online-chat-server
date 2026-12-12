using ChatServer.Modules.Messaging.Domain;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// Use cases of the Messaging module. Every operation re-checks access live (INV-68) through the
/// fail-closed query (INV-52) and persists before it fans out (INV-83).
/// </summary>
internal sealed partial class MessageService(
    MessagingDbContext db,
    IConversationAccessQuery access,
    IRoomAccessQuery rooms,
    IDirectChatPolicy directChats,
    IUserDirectory users,
    IAttachmentCatalog attachments,
    ModuleOutbox<MessagingDbContext> outbox,
    IIntegrationEventPublisher events,
    IRealtimeNotifier notifier,
    UnreadPushCoalescer unreadPushes,
    TimeProvider clock,
    ILogger<MessageService> logger)
{
    // --- conversations -------------------------------------------------------------------------

    public async Task<Result<ConversationDto>> OpenDirectAsync(UserId me, UserId other, CancellationToken ct)
    {
        if (me == other)
        {
            return Result.Fail<ConversationDto>(new ValidationError("direct_with_self", "You cannot message yourself."));
        }

        // An existing chat opens in whatever state it is in, also when the other account is gone (ADR-0029 §1): the caller
        // is one of its two participants by construction, so this reveals nothing. Only a first open needs a live user.
        var (low, high) = Conversation.Canonical(me.Value, other.Value);
        var existing = await FindDirectAsync(low, high, ct);
        if (existing is null && await users.FindByIdAsync(other, ct) is null)
        {
            return Result.Fail<ConversationDto>(new NotFoundError("user_not_found", "User not found."));
        }

        if (existing is null)
        {
            var gate = await directChats.GetStateAsync(me, other, ct) switch
            {
                DirectChatState.Active => Result.Ok(),
                // Frozen (ban) and NotFriends answer identically so a ban is not disclosed (INV-41, INV-42).
                DirectChatState.Frozen or DirectChatState.NotFriends => Result.Fail<Unit>(
                    new ForbiddenError("direct_chat_unavailable", "You cannot start a conversation with this user.")),
                _ => Result.Fail<Unit>(new ForbiddenError("direct_chat_unavailable", "You cannot start a conversation with this user.")),
            };
            if (gate is Fail denied)
            {
                return denied;
            }

            if (Conversation.CreateDirect(me.Value, other.Value, clock.GetUtcNow()) is not Ok<Conversation> created)
            {
                return Result.Fail<ConversationDto>(new UnexpectedError("direct_create_failed", "Could not create the conversation."));
            }

            db.Conversations.Add(created.Value);
            try
            {
                await db.SaveChangesAsync(ct);
                existing = created.Value;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Lost a race with the other participant: use their conversation.
                db.ChangeTracker.Clear();
                existing = await FindDirectAsync(low, high, ct);
            }
        }

        return existing is null
            ? Result.Fail<ConversationDto>(new UnexpectedError("direct_create_failed", "Could not open the conversation."))
            : Result.Ok(await ToDtoAsync(existing, me, ct));
    }

    public async Task<Result<ConversationDto>> OpenRoomAsync(UserId me, RoomId roomId, CancellationToken ct)
    {
        var role = await GetRoleOrNoneAsync(roomId, me, ct);
        if (role == RoomRole.None)
        {
            return Result.Fail<ConversationDto>(new NotFoundError("room_not_found", "Room not found."));
        }

        var conversation = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(c => c.RoomId == roomId.Value, ct);
        if (conversation is null)
        {
            var created = Conversation.CreateForRoom(roomId.Value, clock.GetUtcNow());
            db.Conversations.Add(created);
            try
            {
                await db.SaveChangesAsync(ct);
                conversation = created;

                // INV-70: the role check above does not hold the room, so it may have been deleted since, and RoomDeletedHandler
                // may already have run without seeing this row; nothing would ever remove it. The room's existence, not this
                // caller's role, decides: a ban at this moment must not delete a live room's conversation. The row is committed,
                // so the check runs on a bounded token of its own: a client disconnect here must not skip the cleanup.
                using var afterInsert = PostCommitScope();
                if (!await rooms.ExistsAsync(roomId, afterInsert.Token))
                {
                    await db.Conversations.Where(c => c.Id == created.Id).ExecuteDeleteAsync(CancellationToken.None);
                    return Result.Fail<ConversationDto>(new NotFoundError("room_not_found", "Room not found."));
                }
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                conversation = await db.Conversations.AsNoTracking().SingleAsync(c => c.RoomId == roomId.Value, ct);
            }
        }

        return Result.Ok(await ToDtoAsync(conversation, me, ct));
    }

    // --- messages ------------------------------------------------------------------------------

    public async Task<Result<MessageDto>> SendAsync(
        UserId me, ConversationId conversationId, string? text, long? replyToId, IReadOnlyCollection<Guid> attachmentIds, CancellationToken ct)
    {
        var level = await access.GetAccessOrDenyAsync(conversationId, me, logger, ct);
        if (AccessRules.RequireWrite(level) is Fail denied)
        {
            return denied;
        }

        var ids = attachmentIds.Distinct().Select(i => new AttachmentId(i)).ToList();
        if (ids.Count > Limits.MaxAttachmentsPerMessage)
        {
            return Result.Fail<MessageDto>(new ValidationError(
                "too_many_attachments", $"At most {Limits.MaxAttachmentsPerMessage} attachments per message."));
        }

        var validated = MessageText.Validate(text, hasAttachments: ids.Count > 0);
        if (validated is Fail invalid)
        {
            return invalid;
        }

        if (validated is not Ok<string?> valid)
        {
            return Result.Fail<MessageDto>(new UnexpectedError("validation_failed", "Message validation failed."));
        }

        if (replyToId is { } reply
            && !await db.Messages.AnyAsync(m => m.Id == reply && m.ConversationId == conversationId.Value, ct))
        {
            return Result.Fail<MessageDto>(new ValidationError(
                "reply_target_invalid", "A reply must reference a message in the same conversation."));
        }

        // Claim first (ADR-0024): the drafts are held for this send before the message exists, so two sends cannot both win a file
        // and a crash after this point leaves an expiring claim, never a message that lost its file.
        var claimToken = Guid.CreateVersion7();
        IReadOnlyList<AttachmentInfo> claimed = [];
        if (ids.Count > 0)
        {
            try
            {
                claimed = await attachments.ClaimAsync(conversationId, me, ids, claimToken, ct);
            }
            catch (Exception)
            {
                // A disconnect or a fault between the claim's UPDATE and its answer: no message exists yet, so free the drafts at once.
                await ReleaseClaimAsync(claimToken);
                throw;
            }

            if (claimed.Count != ids.Count)
            {
                await ReleaseClaimAsync(claimToken);
                return Result.Fail<MessageDto>(new ValidationError(
                    "attachment_invalid", "An attachment is unknown, not yours, from another conversation, or already sent."));
            }
        }

        var message = new Message
        {
            ConversationId = conversationId.Value,
            AuthorId = me.Value,
            Text = valid.Value,
            ReplyToId = replyToId,
            CreatedAt = clock.GetUtcNow(),
        };
        var commitStarted = false;
        try
        {
            // INV-41, INV-68: the check at the top ran before the claim, a cross-module call that can last long enough for a ban,
            // an unfriend or a removal to commit. Check again before the transaction, not inside it: the check reads other modules'
            // data through their own connections, and taking one while holding this send's connection and the conversation lock
            // could starve the pool under a burst of sends to one conversation. What remains is the lock wait and the insert (an
            // accepted trade-off). A send without files has nothing slow between the first check and here, so it is not checked
            // twice. Inside this try, a fault or a cancellation of the check frees the drafts through the catch below.
            if (ids.Count > 0
                && AccessRules.RequireWrite(await access.GetAccessOrDenyAsync(conversationId, me, logger, ct)) is Fail lost)
            {
                await ReleaseClaimAsync(claimToken); // no message exists, so the drafts go free at once
                return lost;
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // INV-80: ids are allocated at the INSERT but become visible at the commit, so two sends to one conversation could
            // otherwise commit out of id order and a reader (catch-up paging, the unread count) would skip the lower id for good.
            // Sends to the same conversation serialise from before the INSERT to the commit, so ids commit in order.
            await LockConversationForSendAsync(conversationId, ct);
            db.Messages.Add(message);
            await db.SaveChangesAsync(ct); // INV-83: persisted before anything is pushed.
            if (ids.Count > 0)
            {
                // The message and the event that binds its files commit together (INV-95): a crash after the commit cannot lose the binding.
                await outbox.EnqueueAsync(new MessageAttachmentsClaimed(conversationId, new MessageId(message.Id), me, claimToken, ids), ct);
            }

            commitStarted = true; // from here the outcome is unknown, so a failure must not release the claim
            // A bounded token of its own, not the request's: a client disconnect at this moment must not abandon the commit
            // and leave its outcome in doubt (the drafts would stay claimed with no message).
            using var commitScope = PostCommitScope();
            await tx.CommitAsync(commitScope.Token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } fk)
        {
            // The reply target, or the whole conversation (its room was deleted), went away between the check and the insert;
            // nothing was committed, so the drafts go free at once.
            db.ChangeTracker.Clear();
            await ReleaseClaimAsync(claimToken);
            return fk.ConstraintName == ConversationForeignKey
                ? Result.Fail<MessageDto>(new NotFoundError("conversation_not_found", "Conversation not found."))
                : Result.Fail<MessageDto>(new ValidationError(
                    "reply_target_invalid", "A reply must reference a message in the same conversation."));
        }
        catch (Exception) when (ids.Count > 0 && !commitStarted)
        {
            // The transaction rolled back (or never started): nothing is committed, so the drafts are free at once.
            await ReleaseClaimAsync(claimToken);
            throw;
        }

        var known = claimed.Count == 0
            ? null
            : new Dictionary<long, IReadOnlyList<AttachmentInfo>> { [message.Id] = claimed };
        // The message is committed: from here on the request token (client disconnect) must not abandon the binding or the push (INV-83, INV-03).
        using var postCommit = PostCommitScope();
        var after = postCommit.Token;
        var dto = (await BuildAsync([message], conversationId, known, after))[0];

        // Bind now so recipients can download the files as soon as they see the message. It never throws; if it cannot finish
        // here, the background dispatcher does, and the message stays valid (ADR-0024).
        await outbox.DispatchAsync();
        if (ids.Count > 0)
        {
            await AwaitBindingAsync(conversationId, message.Id, ids.Count, after);
        }
        // A slow inline binding may have used up the budget above: the push gets its own, so it is never skipped for it (INV-03).
        using var pushScope = PostCommitScope();
        await BestEffortAsync(() => notifier.ToConversationAsync(conversationId, "MessagePosted", dto, pushScope.Token), "push MessagePosted");
        await NotifyOthersAsync(conversationId, me, message.Id, pushScope.Token);
        return Result.Ok(dto);
    }

    public async Task<Result<MessageDto>> EditAsync(
        UserId me, ConversationId conversationId, long messageId, string? text, CancellationToken ct)
    {
        var level = await access.GetAccessOrDenyAsync(conversationId, me, logger, ct);
        if (AccessRules.RequireWrite(level) is Fail denied)
        {
            return denied;
        }

        var message = await db.Messages.SingleOrDefaultAsync(m => m.Id == messageId && m.ConversationId == conversationId.Value, ct);
        if (message is null)
        {
            return MessageNotFound<MessageDto>();
        }

        var hasAttachments = (await attachments.GetForMessagesAsync(conversationId, [new MessageId(messageId)], ct)).Count > 0;
        if (message.Edit(me.Value, text, hasAttachments, clock.GetUtcNow()) is Fail rejected)
        {
            return rejected;
        }

        // INV-41, INV-68: check again right before the write, as SendAsync does after a claim, so an edit never lands after a ban
        // or removal that committed while it was being prepared (its attachment lookup is a cross-module call).
        if (AccessRules.RequireWrite(await access.GetAccessOrDenyAsync(conversationId, me, logger, ct)) is Fail lost)
        {
            return lost;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return MessageNotFound<MessageDto>(); // deleted while we were editing
        }

        using var postCommit = PostCommitScope();
        var after = postCommit.Token;
        var dto = (await BuildAsync([message], conversationId, null, after))[0];
        await BestEffortAsync(() => notifier.ToConversationAsync(conversationId, "MessageEdited", dto, after), "push MessageEdited");
        return Result.Ok(dto);
    }

    public async Task<Result<Unit>> DeleteAsync(UserId me, ConversationId conversationId, long messageId, CancellationToken ct)
    {
        var level = await access.GetAccessOrDenyAsync(conversationId, me, logger, ct);
        if (AccessRules.RequireWrite(level) is Fail denied)
        {
            return denied;
        }

        var conversation = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(c => c.Id == conversationId.Value, ct);
        var message = await db.Messages.AsNoTracking()
            .Where(m => m.Id == messageId && m.ConversationId == conversationId.Value)
            .Select(m => new { m.AuthorId })
            .SingleOrDefaultAsync(ct);
        if (conversation is null || message is null)
        {
            return MessageNotFound<Unit>();
        }

        var role = conversation is { Kind: ConversationKind.Room, RoomId: { } roomId }
            ? await GetRoleOrNoneAsync(new RoomId(roomId), me, ct)
            : RoomRole.None;
        if (MessagePolicy.AuthorizeDelete(me.Value, message.AuthorId, conversation.Kind, role) is Fail forbidden)
        {
            return forbidden;
        }

        // Hard delete (spec §2.5.5: not required to be recoverable). Replies keep their text and lose the quote via ON DELETE SET NULL (INV-84).
        if (await db.Messages.Where(m => m.Id == messageId).ExecuteDeleteAsync(ct) == 0)
        {
            return MessageNotFound<Unit>(); // a concurrent delete won; publish and push only once
        }

        using var postCommit = PostCommitScope();
        var after = postCommit.Token;
        await BestEffortAsync(
            () => events.PublishAsync(new MessageDeleted(conversationId, new MessageId(messageId), me), after), "publish MessageDeleted");
        await BestEffortAsync(
            () => notifier.ToConversationAsync(conversationId, "MessageDeleted", new MessageDeletedPush(conversationId.Value, messageId), after),
            "push MessageDeleted");
        return Result.Ok();
    }

    public async Task<Result<HistoryDto>> HistoryAsync(
        UserId me, ConversationId conversationId, long? before, int? limit, CancellationToken ct)
    {
        var level = await access.GetAccessOrDenyAsync(conversationId, me, logger, ct);
        if (AccessRules.RequireRead(level) is Fail denied)
        {
            return denied;
        }

        var requested = HistoryPage.Create(before, limit);
        if (requested is Fail badPage)
        {
            return badPage;
        }

        if (requested is not Ok<HistoryPage> page)
        {
            return Result.Fail<HistoryDto>(new UnexpectedError("invalid_page", "Invalid page request."));
        }

        // Keyset paging on (conversation_id, id DESC): never OFFSET (INV-05). One extra row tells us whether more exist.
        var cursor = page.Value.Before;
        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId.Value && (cursor == null || m.Id < cursor))
            .OrderByDescending(m => m.Id)
            .Take(page.Value.Limit + 1)
            .ToListAsync(ct);

        var hasMore = rows.Count > page.Value.Limit;
        var pageRows = hasMore ? rows[..page.Value.Limit] : rows;
        var dtos = await BuildAsync(pageRows, conversationId, null, ct);
        return Result.Ok(new HistoryDto(dtos, hasMore ? pageRows[^1].Id : null));
    }

    // --- read markers --------------------------------------------------------------------------

    public async Task<Result<Unit>> MarkReadAsync(UserId me, ConversationId conversationId, long lastReadMessageId, CancellationToken ct)
    {
        var level = await access.GetAccessOrDenyAsync(conversationId, me, logger, ct);
        if (AccessRules.RequireRead(level) is Fail denied)
        {
            return denied;
        }

        if (!await db.Messages.AnyAsync(m => m.Id == lastReadMessageId && m.ConversationId == conversationId.Value, ct))
        {
            return Result.Fail<Unit>(new ValidationError("message_not_in_conversation", "That message is not in this conversation."));
        }

        var conversation = conversationId.Value;
        var user = me.Value;

        // The marker only moves forward. The WHERE makes a stale or repeated report touch no row, so the affected-row count
        // tells whether the marker moved (insert or advance) and only then is the user's other tabs and devices told.
        int moved;
        try
        {
            moved = await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO messaging.read_markers (conversation_id, user_id, last_read_message_id)
                VALUES ({conversation}, {user}, {lastReadMessageId})
                ON CONFLICT (conversation_id, user_id)
                DO UPDATE SET last_read_message_id = EXCLUDED.last_read_message_id
                WHERE messaging.read_markers.last_read_message_id < EXCLUDED.last_read_message_id
                """,
                ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // The conversation was deleted (its room went away) after the access check: the same 404 as any other caller gets.
            return Result.Fail<Unit>(new NotFoundError("conversation_not_found", "Conversation not found."));
        }
        if (moved > 0)
        {
            await NotifyReadMarkerMovedAsync(me, conversationId, lastReadMessageId);
        }

        return Result.Ok();
    }

    /// <summary>
    /// Tells every open tab of the reader (group <c>user:{id}</c>, nobody else) that the marker moved, so a badge in another
    /// browser or on another device clears without waiting for the next unread refresh (spec §2.7.1, INV-83). Best effort,
    /// after the commit and on the post-commit token: a lost push is repaired by that refresh (ADR-0017, ADR-0018).
    /// </summary>
    private async Task NotifyReadMarkerMovedAsync(UserId reader, ConversationId conversationId, long lastReadMessageId)
    {
        using var postCommit = PostCommitScope();
        await BestEffortAsync(
            () => notifier.ToUserAsync(reader, "ReadMarkerMoved", new ReadMarkerMovedPush(conversationId.Value, lastReadMessageId), postCommit.Token),
            "push ReadMarkerMoved");
    }

    /// <summary>
    /// Unread counts (capped at 100 per conversation) for the user's DMs and the conversations of every room they are
    /// in, including rooms they never opened (spec §2.7.1: no marker means everything is unread).
    /// </summary>
    public async Task<UnreadDto> UnreadAsync(UserId me, CancellationToken ct)
    {
        var user = me.Value;

        // Access is decided from what is already known instead of one GetAccessOrDenyAsync per conversation (INV-52 stays
        // fail-closed: nothing is listed unless it is positively derived here, and any query failure fails the call):
        //  - room conversation: readable exactly when the room is in GetRoomsOfAsync, which agrees with GetRoleAsync
        //    (a banned or departed member is not listed, INV-66, INV-68);
        //  - direct conversation: readable by its two participants in every DirectChatState (Active is read-write,
        //    Frozen and NotFriends are read-only, see ConversationAccessQuery), so the participant filter is the whole decision.
        // A read marker never grants access, so a marker for a room the user left contributes nothing.
        var roomIds = (await rooms.GetRoomsOfAsync(me, ct)).Select(r => (Guid?)r.Value).ToList();

        // One round trip: the conversation list and a per-conversation count capped at 100 (ADR-0029 §4), each count a bounded
        // correlated subquery on (conversation_id, id) and the read marker (no marker means everything is unread, §2.7.1).
        var counts = await db.Conversations.AsNoTracking()
            .Where(c => (c.Kind == ConversationKind.Direct && (c.DirectUserLowId == user || c.DirectUserHighId == user))
                        || (c.Kind == ConversationKind.Room && roomIds.Contains(c.RoomId)))
            .Select(c => new
            {
                c.Id,
                c.Kind,
                c.RoomId,
                Peer = c.DirectUserLowId == user ? c.DirectUserHighId : c.DirectUserLowId,
                Count = db.Messages
                    .Where(m => m.ConversationId == c.Id
                                && m.AuthorId != user
                                && m.Id > db.ReadMarkers
                                    .Where(r => r.UserId == user && r.ConversationId == c.Id)
                                    .Select(r => r.LastReadMessageId)
                                    .FirstOrDefault())
                    .Take(Limits.MaxUnreadCount)
                    .Count(),
            })
            .Where(x => x.Count > 0)
            .ToListAsync(ct);

        return new UnreadDto(counts.Select(x => x.Kind == ConversationKind.Room
            ? new UnreadItemDto(x.Id, x.Count, "room", x.RoomId, null)
            : new UnreadItemDto(x.Id, x.Count, "direct", null, x.Peer)).ToList());
    }

    // --- helpers -------------------------------------------------------------------------------

    /// <summary>
    /// The background dispatcher may have taken the event between the commit and the inline dispatch, which then returns at once while
    /// the binding is still running. Wait briefly for it so the push does not outrun the files; the push goes out either way.
    /// </summary>
    private async Task AwaitBindingAsync(ConversationId conversationId, long messageId, int expected, CancellationToken ct)
    {
        var until = clock.GetTimestamp() + (long)(BindingWait.TotalSeconds * clock.TimestampFrequency);
        await BestEffortAsync(
            async () =>
            {
                while (!await AttachmentsBoundAsync(conversationId, messageId, expected, ct) && clock.GetTimestamp() < until)
                {
                    await Task.Delay(BindingPoll, ct);
                }
            },
            "wait for the attachment binding");
    }

    private async Task<bool> AttachmentsBoundAsync(ConversationId conversationId, long messageId, int expected, CancellationToken ct)
        => (await attachments.GetForMessagesAsync(conversationId, [new MessageId(messageId)], ct)).Count == expected;

    private static readonly TimeSpan BindingWait = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan BindingPoll = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// Frees the drafts of a send that is known not to have committed its message. Best effort: the claim expires on its own.
    /// It uses its own bounded token, so a client that already disconnected still frees them.
    /// </summary>
    private async Task ReleaseClaimAsync(Guid claimToken)
    {
        using var scope = PostCommitScope();
        await BestEffortAsync(() => attachments.ReleaseAsync(claimToken, scope.Token), "release attachment claim");
    }

    private async Task<Conversation?> FindDirectAsync(Guid low, Guid high, CancellationToken ct)
        => await db.Conversations.AsNoTracking().SingleOrDefaultAsync(
            c => c.Kind == ConversationKind.Direct && c.DirectUserLowId == low && c.DirectUserHighId == high, ct);

    private async Task<RoomRole> GetRoleOrNoneAsync(RoomId roomId, UserId user, CancellationToken ct)
    {
        try
        {
            return await rooms.GetRoleAsync(roomId, user, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail closed: an unknown role is no role.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRoleCheckFailed(logger, ex, roomId);
            return RoomRole.None;
        }
    }

    private async Task<ConversationDto> ToDtoAsync(Conversation conversation, UserId me, CancellationToken ct)
    {
        var level = await access.GetAccessOrDenyAsync(new ConversationId(conversation.Id), me, logger, ct);
        var accessName = level switch
        {
            ConversationAccess.ReadWrite => "readwrite",
            ConversationAccess.ReadOnly => "readonly",
            _ => "none",
        };
        var other = conversation.OtherParticipant(me.Value);
        return new ConversationDto(
            conversation.Id,
            conversation.Kind == ConversationKind.Room ? "room" : "direct",
            conversation.RoomId,
            other,
            accessName,
            level == ConversationAccess.ReadOnly && other is { } peer ? await ReadOnlyReasonAsync(me, new UserId(peer), ct) : null);
    }

    /// <summary>Why a personal chat is read-only, from the caller's side (ADR-0025). A read that fails leaves the reason out: the chat stays read-only.</summary>
    private async Task<string?> ReadOnlyReasonAsync(UserId me, UserId other, CancellationToken ct)
    {
        try
        {
            var standings = await directChats.GetStandingsAsync(me, [other], ct);
            return FormerContactReason.Of(standings.TryGetValue(other, out var standing) ? standing : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail closed: the access level was already decided; an unknown reason is just no reason.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReasonFailed(logger, ex, other);
            return null;
        }
    }

    private async Task<IReadOnlyList<MessageDto>> BuildAsync(
        List<Message> messages,
        ConversationId conversationId,
        Dictionary<long, IReadOnlyList<AttachmentInfo>>? known,
        CancellationToken ct)
    {
        if (messages.Count == 0)
        {
            return [];
        }

        // One batch per page; a deleted author is simply absent and renders as the tombstone (ADR-0029 §1).
        var names = await users.FindManyAsync([.. messages.Select(m => new UserId(m.AuthorId)).Distinct()], ct);

        var replyIds = messages.Where(m => m.ReplyToId is not null).Select(m => m.ReplyToId!.Value).Distinct().ToList();
        var replies = replyIds.Count == 0
            ? []
            : await db.Messages.AsNoTracking()
                .Where(m => replyIds.Contains(m.Id) && m.ConversationId == conversationId.Value)
                .Select(m => new ReplyDto(m.Id, m.AuthorId, m.Text))
                .ToDictionaryAsync(r => r.Id, ct);

        var pending = known is null ? messages : messages.Where(m => !known.ContainsKey(m.Id)).ToList();
        var loaded = pending.Count == 0
            ? []
            : (await attachments.GetForMessagesAsync(conversationId, [.. pending.Select(m => new MessageId(m.Id))], ct))
                .Where(a => a.MessageId is not null)
                .GroupBy(a => a.MessageId!.Value.Value)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<AttachmentInfo>)[.. g]);

        return [.. messages.Select(m =>
        {
            var files = known?.GetValueOrDefault(m.Id) ?? loaded.GetValueOrDefault(m.Id) ?? [];
            var author = names.TryGetValue(new UserId(m.AuthorId), out var summary) ? summary : UserSummary.Tombstone(new UserId(m.AuthorId));
            return new MessageDto(
                m.Id, m.ConversationId, m.AuthorId, author.Username, m.Text, m.CreatedAt, m.EditedAt,
                m.ReplyToId is { } r ? replies.GetValueOrDefault(r) : null,
                [.. files.Select(AttachmentDto.From)]);
        })];
    }

    /// <summary>
    /// People who are not looking at the conversation: the peer of a personal chat gets <c>MessageNotification</c> at once; the
    /// members of a room get one coalesced <c>UnreadChanged</c> per batch window (ADR-0032), never one push per message.
    /// </summary>
    private async Task NotifyOthersAsync(ConversationId conversationId, UserId author, long messageId, CancellationToken ct)
    {
        await BestEffortAsync(
            async () =>
            {
                var conversation = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(c => c.Id == conversationId.Value, ct);
                if (conversation is null)
                {
                    return;
                }

                if (conversation.RoomId is { } room)
                {
                    unreadPushes.Mark(conversationId, new RoomId(room));
                }
                else if (conversation.OtherParticipant(author.Value) is { } peer)
                {
                    await notifier.ToUserAsync(
                        new UserId(peer), "MessageNotification",
                        new MessageNotificationPush(conversationId.Value, messageId, author.Value), ct);
                }
            },
            "push MessageNotification");
    }

    /// <summary>
    /// Transaction-scoped advisory lock held by every send to one conversation from before its INSERT until its commit (INV-80).
    /// Needs an open transaction.
    /// </summary>
    private Task<int> LockConversationForSendAsync(ConversationId conversationId, CancellationToken ct)
    {
        var key = $"messaging.send:{conversationId.Value:N}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    /// <summary>The foreign key from a message to its conversation, as named by the migrations.</summary>
    private const string ConversationForeignKey = "fk_messages_conversations_conversation_id";

    /// <summary>
    /// A token for the steps that follow a commit. It deliberately ignores the request token, which a client
    /// disconnect cancels, and is bounded so a hung push cannot hold the request forever.
    /// </summary>
    private static CancellationTokenSource PostCommitScope() => new(PostCommitBudget);

    private static readonly TimeSpan PostCommitBudget = TimeSpan.FromSeconds(30);

    /// <summary>The data is already committed; a failing, timed-out or cancelled push or handler must not turn the request into an error.</summary>
    private async Task BestEffortAsync(Func<Task> action, string what)
    {
        try
        {
            await action();
        }
#pragma warning disable CA1031 // Persisted data stays correct; delivery is retried by the next history load.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSideEffectFailed(logger, ex, what);
        }
    }

    private static Result<T> MessageNotFound<T>()
        => Result.Fail<T>(new NotFoundError("message_not_found", "Message not found."));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not {What}; the persisted message is unaffected")]
    private static partial void LogSideEffectFailed(ILogger logger, Exception ex, string what);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Room role check failed for room {RoomId}; treating as no access")]
    private static partial void LogRoleCheckFailed(ILogger logger, Exception ex, RoomId roomId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read why the chat with {OtherUserId} is read-only; leaving the reason out")]
    private static partial void LogReasonFailed(ILogger logger, Exception ex, UserId otherUserId);
}
