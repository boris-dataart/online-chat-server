import { describe, expect, it } from 'vitest';
import { Limits } from '../../limits';
import { checkMessageText, describeTextProblem, utf8ByteLength } from './utf8';

describe('UTF-8 message size (INV-10)', () => {
  it('INV10_counts_ascii_as_one_byte_per_character', () => {
    expect(utf8ByteLength('hello')).toBe(5);
    expect(utf8ByteLength('')).toBe(0);
  });

  it('INV10_counts_multi_byte_characters_in_bytes_not_in_string_length', () => {
    expect(utf8ByteLength('€')).toBe(3); // .length is 1
    expect(utf8ByteLength('é')).toBe(2);
    expect(utf8ByteLength('😀')).toBe(4); // .length is 2 (a surrogate pair)
    expect(utf8ByteLength('日本語')).toBe(9);
    expect('€'.length).toBe(1);
  });

  it('INV10_a_lone_surrogate_counts_as_the_three_byte_replacement_character_like_the_server', () => {
    expect(utf8ByteLength('\ud800')).toBe(3);
  });

  it('INV10_accepts_exactly_3072_ascii_bytes_and_rejects_one_more', () => {
    expect(checkMessageText('a'.repeat(Limits.MaxMessageTextBytes), false).problem).toBeNull();
    const over = checkMessageText('a'.repeat(Limits.MaxMessageTextBytes + 1), false);
    expect(over.problem).toEqual({ kind: 'tooLarge', bytes: 3073, overBy: 1 });
  });

  it('INV10_rejects_text_that_is_short_in_characters_but_long_in_bytes', () => {
    const text = '€'.repeat(1025); // 1025 characters, 3075 bytes
    expect(text.length).toBeLessThan(Limits.MaxMessageTextBytes);
    expect(checkMessageText(text, false).problem).toMatchObject({ kind: 'tooLarge', overBy: 3 });
    expect(checkMessageText('€'.repeat(1024), false).problem).toBeNull(); // exactly 3072 bytes
  });

  it('INV10_rejects_emoji_text_over_the_limit_even_though_it_is_under_it_in_utf16_units', () => {
    const text = '😀'.repeat(769); // 1538 UTF-16 units, 3076 bytes
    expect(text.length).toBeLessThan(Limits.MaxMessageTextBytes);
    expect(checkMessageText(text, false).problem).toMatchObject({ kind: 'tooLarge', overBy: 4 });
  });

  it('rejects the NUL character and blank text without attachments, but allows blank text with attachments', () => {
    expect(checkMessageText('a\u0000b', false).problem).toEqual({ kind: 'nul' });
    expect(checkMessageText('   \n ', false).problem).toEqual({ kind: 'empty' });
    expect(checkMessageText('   ', true).problem).toBeNull();
  });

  it('explains how far over the limit the text is', () => {
    expect(describeTextProblem({ kind: 'tooLarge', bytes: 3080, overBy: 8 })).toBe('8 bytes over the 3,072-byte limit. Shorten the message.');
  });
});
