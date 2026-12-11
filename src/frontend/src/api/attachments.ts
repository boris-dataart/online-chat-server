import type { AttachmentDto } from '../realtime/events';
import type { HttpClient } from './http';

/** Attachment codes carry no module prefix. */
export const AttachmentErrors = {
  imageTooLarge: 'image_too_large',
  fileTooLarge: 'file_too_large',
  emptyFile: 'empty_file',
  commentTooLong: 'comment_too_long',
  /** 429: the user's upload budget for the rolling window is spent (INV-102); `retryAfterSeconds` says when it frees. */
  uploadBudgetExceeded: 'upload_budget_exceeded',
  conversationNotFound: 'conversation_not_found',
} as const;

export interface AttachmentsApi {
  /**
   * Uploads one file as a private draft (ADR-0029 §4). The returned id goes into `attachmentIds` when the
   * message is sent. The server needs the optional `comment` field before the file part.
   */
  upload(conversationId: string, file: File, comment: string | null, signal?: AbortSignal): Promise<AttachmentDto>;
  /** Same-origin URL: the session cookie authorises `<img src>` and `<a href>`. Any failure is a 404 (INV-52). */
  downloadUrl(attachmentId: string): string;
}

export function createAttachmentsApi(http: HttpClient): AttachmentsApi {
  return {
    upload(conversationId, file, comment, signal) {
      const form = new FormData();
      if (comment !== null && comment.trim().length > 0) form.append('comment', comment);
      form.append('file', file, file.name);
      return http.request(`/api/attachments/conversations/${encodeURIComponent(conversationId)}`, {
        method: 'POST',
        form,
        ...(signal ? { signal } : {}),
      });
    },
    downloadUrl: (attachmentId) => `/api/attachments/${encodeURIComponent(attachmentId)}`,
  };
}
