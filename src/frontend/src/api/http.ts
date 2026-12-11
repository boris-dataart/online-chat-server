import { networkError, toApiError } from './errors';

export type FetchLike = (input: string, init?: RequestInit) => Promise<Response>;

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';
  body?: unknown;
  /** A multipart body. Sent as is, with no JSON encoding and no Content-Type (the browser adds the boundary). */
  form?: FormData;
  /**
   * Anonymous calls (sign-in, register, password reset) expect a 401 as an ordinary answer, so it
   * must not be reported as "the session ended".
   */
  anonymous?: boolean;
  signal?: AbortSignal;
}

export interface HttpClient {
  request<T>(path: string, options?: RequestOptions): Promise<T>;
  /** Called whenever a session-protected call returns 401 (session revoked or expired). */
  onUnauthorized(listener: () => void): () => void;
}

/**
 * Marker the server requires on a POST that is not JSON (sign-out, room join and leave, friend-request accept and decline,
 * file upload; INV-24, ADR-0029). A form on another port or sub-domain of the same site can post to the API with the
 * session cookie, but it cannot add a header, so this proves the call came from our own page. Sent on every call that
 * changes something, so a new body-less endpoint needs no client change.
 */
const REQUESTED_WITH_HEADER = { 'X-Requested-With': 'chat-web' } as const;

/**
 * JSON over fetch. The session lives in the HttpOnly `chat_session` cookie (ADR-0005), so the client
 * never sees a token: every call is same-origin and sends cookies.
 */
export function createHttpClient(fetchImpl: FetchLike): HttpClient {
  const listeners = new Set<() => void>();

  async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
    const { method = 'GET', body, form, anonymous = false, signal } = options;
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (method !== 'GET') Object.assign(headers, REQUESTED_WITH_HEADER);
    const init: RequestInit = { method, headers, credentials: 'same-origin' };
    if (signal) init.signal = signal;
    if (form !== undefined) {
      init.body = form;
    } else if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }

    let response: Response;
    try {
      response = await fetchImpl(path, init);
    } catch (error) {
      if (error instanceof DOMException && error.name === 'AbortError') throw error;
      throw networkError();
    }

    const parsed = await readBody(response);
    if (!response.ok) {
      if (response.status === 401 && !anonymous) {
        for (const listener of [...listeners]) listener();
      }
      throw toApiError(response.status, parsed, response.headers.get('Retry-After'));
    }
    return parsed as T;
  }

  return {
    request,
    onUnauthorized(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}

async function readBody(response: Response): Promise<unknown> {
  if (response.status === 204 || response.status === 202) return undefined;
  const text = await response.text().catch(() => '');
  if (text.length === 0) return undefined;
  const type = response.headers.get('Content-Type') ?? '';
  if (!type.includes('json')) return undefined;
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return undefined;
  }
}
