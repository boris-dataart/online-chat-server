import { ApiError, describeError } from '../../api/errors';
import { SocialErrors } from '../../api/social';

/** Reasons a friend request can fail, in plain words (spec §2.3.2, ADR-0029 §2). */
export function describeFriendRequestError(error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.code) {
      case SocialErrors.userNotFound:
        return 'No user with that username.';
      case SocialErrors.selfRequest:
        return 'You cannot add yourself.';
      case SocialErrors.alreadyFriends:
        return 'You are already friends.';
      case SocialErrors.requestPending:
        return 'You already sent this user a request.';
      case SocialErrors.requestIncoming:
        return 'This user already sent you a request. Accept it in the Incoming requests list.';
      case SocialErrors.contactBlocked:
        return 'You cannot send a request to this user.';
      case SocialErrors.textTooLong:
        return 'The message is too long.';
    }
  }
  return describeError(error);
}
