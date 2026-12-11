import { describe, expect, it } from 'vitest';
import { ApiError, describeError, networkError, toApiError } from './errors';

describe('toApiError', () => {
  it('reads a domain ProblemDetails: status, code, detail and the field dictionary', () => {
    const error = toApiError(400, {
      type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
      title: 'One or more validation errors occurred.',
      status: 400,
      detail: 'Username must be 3-32 characters.',
      code: 'identity.invalid_username',
      errors: { username: ['Username must be 3-32 characters.'] },
    });

    expect(error.status).toBe(400);
    expect(error.code).toBe('identity.invalid_username');
    expect(error.detail).toBe('Username must be 3-32 characters.');
    expect(error.fieldErrors).toEqual({ username: 'Username must be 3-32 characters.' });
  });

  it('reads the FastEndpoints validator shape: no code, errors as a name/reason array', () => {
    const error = toApiError(400, {
      status: 400,
      instance: '/api/identity/sign-in',
      traceId: 'abc',
      errors: [
        { name: 'Email', reason: "'Email' must not be empty." },
        { name: 'password', reason: 'Too long.' },
        { name: 'Email', reason: 'second message is ignored' },
      ],
    });

    expect(error.code).toBeUndefined();
    expect(error.fieldErrors).toEqual({ email: "'Email' must not be empty.", password: 'Too long.' });
  });

  it('uses the leaf of dotted field names, camel-cased', () => {
    expect(toApiError(400, { errors: { 'request.NewPassword': ['bad'] } }).fieldErrors).toEqual({ newPassword: 'bad' });
  });

  it('tolerates an empty or non-JSON body', () => {
    const error = toApiError(401, undefined);
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(401);
    expect(error.code).toBeUndefined();
    expect(error.fieldErrors).toEqual({});
  });

  it('reads the not-found shape used where existence must not leak (INV-52)', () => {
    const error = toApiError(404, { status: 404, code: 'identity.session_not_found', detail: 'Session not found.' });
    expect(error.code).toBe('identity.session_not_found');
  });
});

describe('describeError', () => {
  it('hides server internals for 5xx and explains network failures', () => {
    expect(describeError(new ApiError(500, { detail: 'NullReferenceException at …' }))).toMatch(/went wrong on the server/);
    expect(describeError(networkError())).toMatch(/could not be reached/);
    expect(describeError(new Error('boom'))).toMatch(/went wrong/);
  });
});
