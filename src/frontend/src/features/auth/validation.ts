import { Limits } from '../../limits';

/**
 * Client-side checks mirroring src/Modules/Identity/Domain/RegistrationRules.cs (spec §2.1, ADR-0029 §1).
 * They only save a round trip; the server re-checks everything and its answer wins.
 * Lengths count UTF-16 code units, the same unit as the server's `string.Length`.
 */

const UsernamePattern = /^[A-Za-z0-9_.-]+$/;
const EmailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

export type FieldErrors<K extends string> = Partial<Record<K, string>>;

export function validateEmail(value: string): string | undefined {
  const email = value.trim();
  if (email.length === 0) return 'Enter your email.';
  if (email.length > Limits.MaxEmailLength) return `Email must be at most ${Limits.MaxEmailLength} characters.`;
  if (!EmailPattern.test(email)) return 'Enter a valid email address, like name@example.com.';
  return undefined;
}

/**
 * For sign-in and password reset: present and within length only. Registration's stricter format
 * check must not lock out an address the server accepted (it parses with MailAddress).
 */
export function validateEmailEntered(value: string): string | undefined {
  const email = value.trim();
  if (email.length === 0) return 'Enter your email.';
  if (email.length > Limits.MaxEmailLength) return `Email must be at most ${Limits.MaxEmailLength} characters.`;
  return undefined;
}

/** Usernames are trimmed by the server, then must be 3–32 characters of letters, digits, `_ . -`. */
export function validateUsername(value: string): string | undefined {
  const username = value.trim();
  if (username.length === 0) return 'Choose a username.';
  if (
    username.length < Limits.MinUsernameLength ||
    username.length > Limits.MaxUsernameLength ||
    !UsernamePattern.test(username)
  ) {
    return `Username must be ${Limits.MinUsernameLength}–${Limits.MaxUsernameLength} characters: letters, digits, "_", "." or "-".`;
  }
  return undefined;
}

/** Passwords are never trimmed: leading and trailing spaces are part of the password. */
export function validateNewPassword(value: string): string | undefined {
  if (value.length < Limits.MinPasswordLength || value.length > Limits.MaxPasswordLength) {
    return `Password must be ${Limits.MinPasswordLength}–${Limits.MaxPasswordLength} characters.`;
  }
  return undefined;
}

export function validateConfirmation(password: string, confirmation: string): string | undefined {
  if (confirmation.length === 0) return 'Repeat the password.';
  if (password !== confirmation) return 'Passwords do not match.';
  return undefined;
}

/** For sign-in and "current password" fields: just present and within the server's bound. */
export function validateExistingPassword(value: string): string | undefined {
  if (value.length === 0) return 'Enter your password.';
  if (value.length > Limits.MaxPasswordLength) return `Password must be at most ${Limits.MaxPasswordLength} characters.`;
  return undefined;
}

export function hasErrors<K extends string>(errors: FieldErrors<K>): boolean {
  return Object.values(errors).some(Boolean);
}
