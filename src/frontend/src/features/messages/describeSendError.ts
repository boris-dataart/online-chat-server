import { ApiError, describeError } from '../../api/errors';
import { AttachmentErrors } from '../../api/attachments';
import { MessagingErrors } from '../../api/messaging';
import { Limits } from '../../limits';
import { formatBytes } from './format';

/** What the composer should do besides showing the message. */
export type FollowUp = 'none' | 'checkAccess' | 'dropReply' | 'resetUploads' | 'messageGone';

export interface ComposerFailure {
  message: string;
  followUp: FollowUp;
}

/**
 * Maps a failed send, edit or upload to feedback and a next step. Codes are matched, never message text (ADR-0003).
 * A 404 on a write is ambiguous: the chat may have become read-only (uploads answer 404 then) or access may be gone, so the
 * owner re-checks access instead of guessing (INV-52, INV-68).
 */
export function describeComposerError(error: unknown): ComposerFailure {
  if (!(error instanceof ApiError)) return { message: describeError(error), followUp: 'none' };
  switch (error.code) {
    case MessagingErrors.messageTooLarge:
      return { message: `The message is over the ${Limits.MaxMessageTextBytes.toLocaleString()}-byte limit.`, followUp: 'none' };
    case MessagingErrors.messageEmpty:
      return { message: 'Write a message or attach a file.', followUp: 'none' };
    case MessagingErrors.messageInvalidCharacters:
      return { message: 'The message contains a character that cannot be sent.', followUp: 'none' };
    case MessagingErrors.conversationReadOnly:
      return { message: 'This chat is read-only now, so nothing can be sent.', followUp: 'checkAccess' };
    case MessagingErrors.replyTargetInvalid:
      return { message: 'The message you replied to no longer exists. Your text was kept.', followUp: 'dropReply' };
    case MessagingErrors.attachmentInvalid:
    case MessagingErrors.attachmentConflict:
      return { message: 'An attachment could not be attached to the message. Try sending again.', followUp: 'resetUploads' };
    case 'too_many_attachments':
      return { message: `A message can have at most ${Limits.MaxAttachmentsPerMessage} attachments.`, followUp: 'none' };
    case MessagingErrors.messageEditForbidden:
      return { message: 'Only the author can edit a message.', followUp: 'none' };
    case MessagingErrors.messageNotFound:
      return { message: 'This message no longer exists.', followUp: 'messageGone' };
    case AttachmentErrors.imageTooLarge:
      return { message: `An image is larger than the ${formatBytes(Limits.MaxImageBytes)} limit.`, followUp: 'none' };
    case AttachmentErrors.fileTooLarge:
      return { message: `A file is larger than the ${formatBytes(Limits.MaxFileBytes)} limit.`, followUp: 'none' };
    case AttachmentErrors.emptyFile:
      return { message: 'An attachment is empty.', followUp: 'none' };
    case AttachmentErrors.uploadBudgetExceeded:
      return { message: `You have uploaded a lot of files recently. You can upload again ${waitText(error.retryAfterSeconds)}.`, followUp: 'none' };
    case AttachmentErrors.commentTooLong:
      return { message: `An attachment comment is longer than ${Limits.MaxAttachmentCommentLength} characters.`, followUp: 'none' };
    default:
      break;
  }
  if (error.status === 404) return { message: 'This chat is no longer available for writing.', followUp: 'checkAccess' };
  if (error.status === 413) return { message: 'The file is too large to upload.', followUp: 'none' };
  return { message: describeError(error), followUp: 'none' };
}

/** "in 5 minutes", rounded up, since the upload budget frees over up to an hour; seconds below a minute. */
function waitText(seconds: number | undefined): string {
  if (seconds === undefined) return 'later';
  if (seconds < 60) return `in ${seconds} s`;
  const minutes = Math.ceil(seconds / 60);
  return minutes === 1 ? 'in 1 minute' : `in ${minutes} minutes`;
}
