import { describe, expect, it, vi } from 'vitest';
import { ApiError } from './errors';
import { createHttpClient, type FetchLike } from './http';
import { createAttachmentsApi } from './attachments';
import { createIdentityApi } from './identity';
import { createRoomsApi } from './rooms';
import { createSocialApi } from './social';

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/problem+json' } });
}

function fakeFetch(response: Response | (() => Response)) {
  return vi.fn<FetchLike>().mockImplementation(async () => (typeof response === 'function' ? response() : response));
}

function lastInit(fetchMock: ReturnType<typeof fakeFetch>): RequestInit {
  const call = fetchMock.mock.calls.at(-1);
  if (!call) throw new Error('fetch was not called');
  return call[1] ?? {};
}

describe('http client', () => {
  it('sends JSON same-origin with cookies, and returns undefined for an empty 2xx', async () => {
    const fetchMock = fakeFetch(new Response(null, { status: 204 }));
    const http = createHttpClient(fetchMock);

    await expect(http.request('/api/x', { method: 'POST', body: { a: 1 } })).resolves.toBeUndefined();

    const init = lastInit(fetchMock);
    expect(init.method).toBe('POST');
    expect(init.credentials).toBe('same-origin');
    expect(init.body).toBe('{"a":1}');
    expect((init.headers as Record<string, string>)['Content-Type']).toBe('application/json');
  });

  it('sends a multipart body as is, without a JSON Content-Type, so the browser adds the boundary', async () => {
    const fetchMock = fakeFetch(new Response(null, { status: 204 }));
    const http = createHttpClient(fetchMock);
    const form = new FormData();
    form.append('comment', 'hello');
    form.append('file', new File(['x'], 'a.txt'));

    await http.request('/api/attachments/conversations/c-1', { method: 'POST', form });

    const init = lastInit(fetchMock);
    expect(init.body).toBe(form);
    expect(Object.keys(init.headers as Record<string, string>)).not.toContain('Content-Type');
    const parts = [...(init.body as FormData).keys()];
    expect(parts).toEqual(['comment', 'file']); // the server reads the comment before the file part
  });

  it('parses a JSON body', async () => {
    const http = createHttpClient(fakeFetch(json(200, { userId: 'u1' })));
    await expect(http.request('/api/identity/me')).resolves.toEqual({ userId: 'u1' });
  });

  it('turns a problem response into an ApiError', async () => {
    const http = createHttpClient(fakeFetch(json(409, { status: 409, code: 'identity.email_taken' })));
    const error = await http.request('/api/identity/register', { method: 'POST', anonymous: true }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).code).toBe('identity.email_taken');
  });

  it('INV98_a_429_carries_the_retry_after_header_into_the_ApiError', async () => {
    const response = () =>
      new Response(JSON.stringify({ status: 429, code: 'rate_limited' }), {
        status: 429,
        headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '42' },
      });
    const http = createHttpClient(fakeFetch(response));

    const error = (await http.request('/api/identity/sign-in', { method: 'POST', anonymous: true }).catch((e: unknown) => e)) as ApiError;

    expect(error.status).toBe(429);
    expect(error.retryAfterSeconds).toBe(42);
  });

  it('reports a 401 on a protected call as "session ended", but not on an anonymous one', async () => {
    const listener = vi.fn();
    const http = createHttpClient(fakeFetch(() => new Response(null, { status: 401 })));
    http.onUnauthorized(listener);

    await http.request('/api/identity/sign-in', { method: 'POST', anonymous: true }).catch(() => undefined);
    expect(listener).not.toHaveBeenCalled();

    await http.request('/api/identity/sessions').catch(() => undefined);
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('maps a fetch failure to a network ApiError', async () => {
    const http = createHttpClient(vi.fn<FetchLike>().mockRejectedValue(new TypeError('Failed to fetch')));
    const error = (await http.request('/api/identity/me').catch((e: unknown) => e)) as ApiError;
    expect(error.isNetwork).toBe(true);
  });
});

describe('identity api', () => {
  it('INV27_sign_in_sends_keepSignedIn_as_chosen', async () => {
    const fetchMock = fakeFetch(() => new Response(null, { status: 200 }));
    const api = createIdentityApi(createHttpClient(fetchMock));

    await api.signIn({ email: 'a@b.co', password: 'pw-123456', keepSignedIn: true });
    expect(fetchMock).toHaveBeenLastCalledWith('/api/identity/sign-in', expect.anything());
    expect(JSON.parse(lastInit(fetchMock).body as string)).toEqual({ email: 'a@b.co', password: 'pw-123456', keepSignedIn: true });

    await api.signIn({ email: 'a@b.co', password: 'pw-123456', keepSignedIn: false });
    expect(JSON.parse(lastInit(fetchMock).body as string)).toMatchObject({ keepSignedIn: false });
  });

  it('INV24_sign_out_posts_to_sign_out_and_revoke_targets_one_session', async () => {
    const fetchMock = fakeFetch(() => new Response(null, { status: 204 }));
    const api = createIdentityApi(createHttpClient(fetchMock));

    await api.signOut();
    expect(fetchMock).toHaveBeenLastCalledWith('/api/identity/sign-out', expect.objectContaining({ method: 'POST' }));
    // A form post from another origin cannot add this header, so it cannot sign the user out.
    expect(lastInit(fetchMock).headers).toMatchObject({ 'X-Requested-With': 'chat-web' });

    await api.revokeSession('0193d1f0-aaaa-7bbb-8ccc-000000000001');
    expect(fetchMock).toHaveBeenLastCalledWith(
      '/api/identity/sessions/0193d1f0-aaaa-7bbb-8ccc-000000000001',
      expect.objectContaining({ method: 'DELETE' }),
    );
  });

  it('INV24_sends_the_custom_header_on_every_call_that_changes_something_and_not_on_reads', async () => {
    const fetchMock = fakeFetch(() => new Response(null, { status: 204 }));
    const http = createHttpClient(fetchMock);
    const identity = createIdentityApi(http);
    const rooms = createRoomsApi(http);
    const social = createSocialApi(http);
    const id = '0193d1f0-aaaa-7bbb-8ccc-000000000001';

    // The body-less POSTs a form on another origin could otherwise reach (ADR-0033), then a JSON one and a DELETE.
    await identity.signOut();
    await rooms.join(id);
    await rooms.leave(id);
    await social.acceptFriendRequest(id);
    await social.declineFriendRequest(id);
    await identity.changePassword({ currentPassword: 'old-pass-1', newPassword: 'new-pass-2' });
    await identity.revokeSession(id);
    expect(fetchMock).toHaveBeenCalledTimes(7);
    for (const call of fetchMock.mock.calls) {
      expect(call[1]?.headers, call[0]).toMatchObject({ 'X-Requested-With': 'chat-web' });
    }

    fetchMock.mockClear();
    await identity.me();
    await rooms.join(id).then(() => rooms.mine());
    const reads = fetchMock.mock.calls.filter((call) => (call[1]?.method ?? 'GET') === 'GET');
    expect(reads.length).toBeGreaterThan(0);
    for (const call of reads) {
      expect((call[1]?.headers ?? {}) as Record<string, string>).not.toHaveProperty('X-Requested-With');
    }
  });

  it('INV24_a_file_upload_carries_the_custom_header_and_lets_the_browser_set_the_content_type', async () => {
    const fetchMock = fakeFetch(
      () => new Response(JSON.stringify({ id: 'a' }), { status: 201, headers: { 'Content-Type': 'application/json' } }),
    );
    await createAttachmentsApi(createHttpClient(fetchMock)).upload('c1', new File(['x'], 'x.txt'), null);

    const headers = lastInit(fetchMock).headers as Record<string, string>;
    expect(headers).toMatchObject({ 'X-Requested-With': 'chat-web' });
    expect(headers).not.toHaveProperty('Content-Type');
  });

  it('deletes the account with the password in a DELETE body', async () => {
    const fetchMock = fakeFetch(() => new Response(null, { status: 204 }));
    await createIdentityApi(createHttpClient(fetchMock)).deleteAccount('secret-pass');
    expect(fetchMock).toHaveBeenLastCalledWith('/api/identity/account', expect.objectContaining({ method: 'DELETE' }));
    expect(JSON.parse(lastInit(fetchMock).body as string)).toEqual({ password: 'secret-pass' });
  });
});
