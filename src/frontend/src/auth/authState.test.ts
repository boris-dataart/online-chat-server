import { describe, expect, it } from 'vitest';
import { alice } from '../test/fakeApi';
import { authReducer, initialAuthState, type AuthState } from './authState';

describe('authReducer', () => {
  it('starts unknown and records the signed-in user', () => {
    expect(initialAuthState).toEqual({ status: 'unknown' });
    expect(authReducer(initialAuthState, { type: 'signedIn', user: alice })).toEqual({ status: 'signedIn', user: alice });
  });

  it('keeps an explicit sign-out reason when a late automatic 401 arrives', () => {
    const deleted: AuthState = { status: 'signedOut', reason: 'accountDeleted' };
    expect(authReducer(deleted, { type: 'signedOut', reason: 'sessionEnded' })).toBe(deleted);
    expect(authReducer(deleted, { type: 'signedOut', reason: 'none' })).toBe(deleted);
  });

  it('lets an explicit action replace an automatic reason', () => {
    const ended: AuthState = { status: 'signedOut', reason: 'sessionEnded' };
    expect(authReducer(ended, { type: 'signedOut', reason: 'accountDeleted' })).toEqual({
      status: 'signedOut',
      reason: 'accountDeleted',
    });
  });

  it('does not drop a signed-in user because a background check could not reach the server', () => {
    const signedIn: AuthState = { status: 'signedIn', user: alice };
    expect(authReducer(signedIn, { type: 'unavailable' })).toBe(signedIn);
    expect(authReducer(initialAuthState, { type: 'unavailable' })).toEqual({ status: 'unavailable' });
  });
});
