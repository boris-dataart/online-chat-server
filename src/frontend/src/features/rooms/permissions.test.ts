import { describe, expect, it } from 'vitest';
import { canDeleteMessage, canEditMessage } from './permissions';

const mineMsg = { authorId: 'me' };
const theirMsg = { authorId: 'them' };

describe('message permissions (mirror of MessagePolicy)', () => {
  it('INV81_only_the_author_edits_and_only_when_the_chat_is_writable', () => {
    expect(canEditMessage(mineMsg, 'me', 'readwrite')).toBe(true);
    expect(canEditMessage(theirMsg, 'me', 'readwrite')).toBe(false);
    expect(canEditMessage(mineMsg, 'me', 'readonly')).toBe(false);
    expect(canEditMessage(mineMsg, 'me', 'none')).toBe(false);
  });

  it('INV82_the_author_deletes_in_a_room_whatever_their_role', () => {
    for (const role of ['Member', 'Admin', 'Owner'] as const) {
      expect(canDeleteMessage(mineMsg, 'me', role, 'readwrite')).toBe(true);
    }
  });

  it('INV64_INV82_admins_and_the_owner_delete_other_peoples_messages_members_do_not', () => {
    expect(canDeleteMessage(theirMsg, 'me', 'Admin', 'readwrite')).toBe(true);
    expect(canDeleteMessage(theirMsg, 'me', 'Owner', 'readwrite')).toBe(true);
    expect(canDeleteMessage(theirMsg, 'me', 'Member', 'readwrite')).toBe(false);
    expect(canDeleteMessage(theirMsg, 'me', 'None', 'readwrite')).toBe(false);
  });

  it('INV82_INV43_a_personal_chat_has_no_admins', () => {
    expect(canDeleteMessage(mineMsg, 'me', null, 'readwrite')).toBe(true);
    expect(canDeleteMessage(theirMsg, 'me', null, 'readwrite')).toBe(false);
  });

  it('INV41_nothing_is_deletable_in_a_read_only_or_inaccessible_chat', () => {
    for (const access of ['readonly', 'none'] as const) {
      expect(canDeleteMessage(mineMsg, 'me', 'Owner', access)).toBe(false);
      expect(canDeleteMessage(mineMsg, 'me', null, access)).toBe(false);
    }
  });
});
