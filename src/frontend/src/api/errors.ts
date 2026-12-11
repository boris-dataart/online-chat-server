/**
 * One error type for every failed API call.
 *
 * The server answers failures in two shapes (ADR-0003):
 * - Domain errors: ProblemDetails with a `code` (for example `identity.email_taken`), and for 400s
 *   an `errors` dictionary `{ field: [message] }`.
 * - Request validators and malformed JSON (FastEndpoints): ProblemDetails with no `code`, and
 *   `errors` as an array of `{ name, reason }`.
 * Both are normalised here so screens only look at `status`, `code` and `fieldErrors`.
 */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string | undefined;
  readonly detail: string | undefined;
  readonly fieldErrors: Readonly<Record<string, string>>;
  /** Whole seconds until a 429 may be retried (the `Retry-After` header, else the body's `retryAfterSeconds`). */
  readonly retryAfterSeconds: number | undefined;

  constructor(
    status: number,
    options: { code?: string; detail?: string; fieldErrors?: Record<string, string>; retryAfterSeconds?: number } = {},
  ) {
    super(options.detail ?? `Request failed with status ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.code = options.code;
    this.detail = options.detail;
    this.fieldErrors = options.fieldErrors ?? {};
    this.retryAfterSeconds = options.retryAfterSeconds;
  }

  /** The server's per-IP limit on authentication endpoints (INV-98). */
  get isRateLimited(): boolean {
    return this.status === 429;
  }

  /** Network failure or an unreadable response: the server could not be reached. */
  get isNetwork(): boolean {
    return this.status === 0;
  }
}

export const NetworkErrorCode = 'network';

/** The per-account sign-in back-off (INV-102): a 429 whose way out is a password reset, not just waiting. */
export const SignInThrottledCode = 'identity.sign_in_throttled';

function lowerFirst(name: string): string {
  return name.length === 0 ? name : name[0]!.toLowerCase() + name.slice(1);
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** Field names arrive as `email`, `Email` or `request.Email`; screens use camelCase leaf names. */
function fieldKey(raw: string): string {
  const leaf = raw.split('.').pop() ?? raw;
  return lowerFirst(leaf);
}

function readFieldErrors(errors: unknown): Record<string, string> {
  const result: Record<string, string> = {};
  if (Array.isArray(errors)) {
    for (const item of errors) {
      if (isRecord(item) && typeof item.name === 'string' && typeof item.reason === 'string') {
        const key = fieldKey(item.name);
        result[key] ??= item.reason;
      }
    }
  } else if (isRecord(errors)) {
    for (const [name, messages] of Object.entries(errors)) {
      const first = Array.isArray(messages) ? messages.find((m) => typeof m === 'string') : messages;
      if (typeof first === 'string') {
        result[fieldKey(name)] ??= first;
      }
    }
  }
  return result;
}

/** Builds an ApiError from a status code and a parsed (or unparseable) response body. */
export function toApiError(status: number, body: unknown, retryAfterHeader?: string | null): ApiError {
  const header = readSeconds(retryAfterHeader);
  if (!isRecord(body)) {
    return new ApiError(status, { retryAfterSeconds: header });
  }
  const code = typeof body.code === 'string' ? body.code : undefined;
  const detail = typeof body.detail === 'string' && body.detail.length > 0 ? body.detail : undefined;
  const retryAfterSeconds = header ?? readSeconds(body.retryAfterSeconds);
  return new ApiError(status, { code, detail, fieldErrors: readFieldErrors(body.errors), retryAfterSeconds });
}

/** `Retry-After` may also be an HTTP date; the server sends delay-seconds, so anything else is ignored. */
function readSeconds(value: unknown): number | undefined {
  const text = typeof value === 'number' ? String(value) : typeof value === 'string' ? value.trim() : '';
  if (!/^\d+$/.test(text)) return undefined;
  const seconds = Number(text);
  return Number.isSafeInteger(seconds) ? seconds : undefined;
}

export function networkError(): ApiError {
  return new ApiError(0, { code: NetworkErrorCode, detail: 'The server could not be reached. Check your connection and try again.' });
}

/** A short, user-facing message for errors a screen does not handle specifically. */
export function describeError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.isNetwork) return error.detail ?? 'The server could not be reached.';
    if (error.isRateLimited) {
      const seconds = error.retryAfterSeconds;
      if (error.code === SignInThrottledCode) {
        const wait = seconds === undefined ? 'in a moment' : `in ${seconds} s`;
        return `Too many failed sign-in attempts for this account, try again ${wait} or reset your password.`;
      }
      return seconds === undefined ? 'Too many attempts, try again in a moment.' : `Too many attempts, try again in ${seconds} s.`;
    }
    if (error.status >= 500) return 'Something went wrong on the server. Please try again.';
    if (error.detail) return error.detail;
    return `The request failed (${error.status}).`;
  }
  return 'Something went wrong. Please try again.';
}
