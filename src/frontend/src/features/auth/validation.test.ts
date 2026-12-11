import { describe, expect, it } from 'vitest';
import {
  validateConfirmation,
  validateEmail,
  validateExistingPassword,
  validateNewPassword,
  validateUsername,
} from './validation';

describe('validateUsername (ADR-0029 §1: 3–32 of letters, digits, _ . -)', () => {
  it.each(['abc', 'a'.repeat(32), 'john.doe', 'x_y-z', 'ABC123', '  bob  '])('accepts %j', (name) => {
    expect(validateUsername(name)).toBeUndefined();
  });

  it.each(['', 'ab', 'a'.repeat(33), 'has space', 'émile', 'a@b', 'name!', '   '])('rejects %j', (name) => {
    expect(validateUsername(name)).toBeDefined();
  });
});

describe('validateNewPassword (8–128, never trimmed)', () => {
  it('counts spaces as characters', () => {
    expect(validateNewPassword('  abcde ')).toBeUndefined();
    expect(validateNewPassword('       ')).toBeDefined();
  });

  it('enforces both bounds', () => {
    expect(validateNewPassword('a'.repeat(7))).toBeDefined();
    expect(validateNewPassword('a'.repeat(8))).toBeUndefined();
    expect(validateNewPassword('a'.repeat(128))).toBeUndefined();
    expect(validateNewPassword('a'.repeat(129))).toBeDefined();
  });
});

describe('validateEmail', () => {
  it('accepts a normal address and trims it', () => {
    expect(validateEmail(' alice@example.com ')).toBeUndefined();
  });

  it.each(['', 'alice', 'alice@', 'alice@host', 'a b@example.com'])('rejects %j', (email) => {
    expect(validateEmail(email)).toBeDefined();
  });

  it('rejects addresses longer than 320 characters', () => {
    expect(validateEmail(`${'a'.repeat(310)}@example.com`)).toMatch(/320/);
  });
});

describe('validateConfirmation and validateExistingPassword', () => {
  it('requires an exact match', () => {
    expect(validateConfirmation('secret-1', 'secret-1')).toBeUndefined();
    expect(validateConfirmation('secret-1', 'secret-1 ')).toBe('Passwords do not match.');
    expect(validateConfirmation('secret-1', '')).toBeDefined();
  });

  it('only checks presence and the upper bound for an existing password', () => {
    expect(validateExistingPassword('x')).toBeUndefined();
    expect(validateExistingPassword('')).toBeDefined();
    expect(validateExistingPassword('a'.repeat(129))).toBeDefined();
  });
});
