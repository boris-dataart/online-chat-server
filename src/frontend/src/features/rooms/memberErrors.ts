import { ApiError, describeError } from '../../api/errors';

/** A member action that hits 404 means the user is no longer in the room (not that the room is gone). */
export function describeMemberActionError(error: unknown): string {
  if (error instanceof ApiError && error.status === 404) return 'That user is no longer a member of this room.';
  return describeError(error);
}
