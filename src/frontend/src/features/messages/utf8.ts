import { Limits } from '../../limits';

const encoder = new TextEncoder();

/**
 * Size of `text` as the server measures it: UTF-8 bytes (ADR-0029 §4, INV-10). JS `.length` counts UTF-16 code
 * units, which under-counts "€" (1 unit, 3 bytes) and emoji (2 units, 4 bytes). A lone surrogate encodes as
 * U+FFFD (3 bytes), the same replacement .NET's UTF-8 encoder makes.
 */
export function utf8ByteLength(text: string): number {
  return encoder.encode(text).length;
}

export type TextProblem =
  | { kind: 'empty' }
  | { kind: 'nul' }
  | { kind: 'tooLarge'; bytes: number; overBy: number };

export interface TextCheck {
  bytes: number;
  problem: TextProblem | null;
}

/**
 * The checks the server makes on message text, run before sending so the user gets feedback instead of a 413.
 * Text may be blank only when the message carries attachments.
 */
export function checkMessageText(text: string, hasAttachments: boolean): TextCheck {
  const bytes = utf8ByteLength(text);
  if (text.includes('\u0000')) return { bytes, problem: { kind: 'nul' } };
  if (bytes > Limits.MaxMessageTextBytes) {
    return { bytes, problem: { kind: 'tooLarge', bytes, overBy: bytes - Limits.MaxMessageTextBytes } };
  }
  if (text.trim().length === 0 && !hasAttachments) return { bytes, problem: { kind: 'empty' } };
  return { bytes, problem: null };
}

/** The byte counter shows from this size on, so it is not noise for ordinary messages. */
export const CounterThresholdBytes = Math.floor(Limits.MaxMessageTextBytes * 0.8);

export function describeTextProblem(problem: TextProblem): string {
  switch (problem.kind) {
    case 'empty':
      return 'Write a message or attach a file.';
    case 'nul':
      return 'The message contains a character that cannot be sent (NUL).';
    case 'tooLarge':
      return `${problem.overBy.toLocaleString()} bytes over the ${Limits.MaxMessageTextBytes.toLocaleString()}-byte limit. Shorten the message.`;
  }
}
