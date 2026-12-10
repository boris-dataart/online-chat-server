using System.Text;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Social.Domain;

/// <summary>What currently exists between two users, as read from the database.</summary>
internal sealed record PairState(bool Banned, bool Friends, bool PendingOutgoing, bool PendingIncoming)
{
    public static readonly PairState None = new(false, false, false, false);
}

/// <summary>Pure contact rules (spec §2.3, INV-40, INV-41).</summary>
internal static class FriendRequestRules
{
    public static Result<Unit> Validate(UserId from, UserId to, string? text, PairState state)
    {
        if (from == to)
        {
            return Fail(new ValidationError("social.self_request", "You cannot send a friend request to yourself."));
        }

        if (text is not null && Encoding.UTF8.GetByteCount(text) > Limits.MaxFriendRequestTextLength)
        {
            return Fail(new ValidationError(
                "social.text_too_long", $"Request text must be at most {Limits.MaxFriendRequestTextLength} bytes."));
        }

        // A ban in either direction blocks contact; the response does not say who banned whom.
        if (state.Banned)
        {
            return Fail(new ForbiddenError("social.contact_blocked", "You cannot contact this user."));
        }

        if (state.Friends)
        {
            return Fail(new ConflictError("social.already_friends", "You are already friends."));
        }

        if (state.PendingOutgoing)
        {
            return Fail(new ConflictError("social.request_pending", "A friend request is already pending."));
        }

        if (state.PendingIncoming)
        {
            return Fail(new ConflictError("social.request_incoming", "This user already sent you a request; accept it instead."));
        }

        return Result.Ok();
    }

    public static Result<Unit> ValidateBan(UserId banner, UserId banned)
        => banner == banned
            ? Fail(new ValidationError("social.self_ban", "You cannot ban yourself."))
            : Result.Ok();

    private static Result<Unit> Fail(Error error) => Result.Fail<Unit>(error);
}
