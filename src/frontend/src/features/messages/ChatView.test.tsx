import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../api/errors';
import { Limits } from '../../limits';
import type { MessageDto } from '../../realtime/events';
import {
  alice,
  attachment,
  createFakeApi,
  createFakeHub,
  directChat,
  friend,
  member,
  message,
  renderApp,
  room,
  type FakeApi,
  type FakeHub,
} from '../../test/fakeApi';
import { fileOf, PngHead } from '../../test/files';

const ROOM_CONVERSATION = 'c-r-1';

function mine(overrides: Partial<MessageDto> = {}): MessageDto {
  return message({ conversationId: ROOM_CONVERSATION, authorId: alice.userId, authorName: alice.username, ...overrides });
}
function theirs(overrides: Partial<MessageDto> = {}): MessageDto {
  return message({ conversationId: ROOM_CONVERSATION, ...overrides });
}

function roomApi(role: 'Owner' | 'Admin' | 'Member', history: MessageDto[]): FakeApi {
  const api = createFakeApi(alice);
  api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: role }));
  api.rooms.members.mockResolvedValue([member('u-olga', 'olga', 'Owner'), member('u-alice', 'alice', role === 'Owner' ? 'Owner' : role), member('u-bob', 'bob')]);
  // The server answers newest first.
  api.messaging.history.mockResolvedValue({ messages: [...history].sort((a, b) => b.id - a.id), nextBefore: null });
  return api;
}

async function openRoom(api: FakeApi, hub: FakeHub = createFakeHub()) {
  renderApp(api, '/rooms/r-1', hub);
  await screen.findByRole('list', { name: 'Messages' });
  return hub;
}

function rowOf(text: string) {
  return screen.getByText(text).closest('article') as HTMLElement;
}

async function chooseAction(user: ReturnType<typeof userEvent.setup>, text: string, action: string) {
  const row = rowOf(text);
  await user.click(within(row).getByRole('button', { name: /Actions for the message/ }));
  await user.click(await screen.findByRole('menuitem', { name: action }));
}

describe('replies (spec §2.5.3)', () => {
  it('replying quotes the parent in the composer and sends replyToId, and the sent reply shows the quote', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', [theirs({ id: 5, text: 'ship it on Friday?' })]);
    api.messaging.send.mockResolvedValue(
      mine({ id: 6, text: 'works for me', replyTo: { id: 5, authorId: 'u-bob', text: 'ship it on Friday?' } }),
    );
    await openRoom(api);

    await chooseAction(user, 'ship it on Friday?', 'Reply');
    expect(screen.getByText(/Replying to/)).toHaveTextContent('Replying to bob: ship it on Friday?');

    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'works for me{Enter}');

    expect(api.messaging.send).toHaveBeenCalledWith(ROOM_CONVERSATION, { text: 'works for me', replyToId: 5 });
    const quote = await screen.findByRole('button', { name: 'Replied to bob: ship it on Friday?' });
    expect(quote).toBeInTheDocument();
    expect(screen.queryByText(/Replying to/)).not.toBeInTheDocument(); // the chip is gone after sending
  });

  it('INV84_when_the_quoted_message_is_deleted_live_the_reply_keeps_its_text_and_shows_a_placeholder', async () => {
    const api = roomApi('Member', [
      theirs({ id: 5, text: 'parent text' }),
      mine({ id: 6, text: 'my answer', replyTo: { id: 5, authorId: 'u-bob', text: 'parent text' } }),
    ]);
    const hub = await openRoom(api);
    expect(screen.getByRole('button', { name: 'Replied to bob: parent text' })).toBeInTheDocument();

    act(() => hub.emit('MessageDeleted', { conversationId: ROOM_CONVERSATION, messageId: 5 }));

    expect(await screen.findByText('Original message was deleted')).toBeInTheDocument();
    expect(screen.getByText('my answer')).toBeInTheDocument();
    expect(screen.queryByText('parent text')).not.toBeInTheDocument();
  });

  it('INV84_a_reply_the_server_sends_without_a_parent_shows_no_quote_at_all', async () => {
    await openRoom(roomApi('Member', [mine({ id: 6, text: 'orphan reply', replyTo: null })]));
    expect(screen.getByText('orphan reply')).toBeInTheDocument();
    expect(screen.queryByText('Original message was deleted')).not.toBeInTheDocument();
  });

  it('a reply_target_invalid answer drops the reply chip and keeps the typed text', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', [theirs({ id: 5, text: 'parent' })]);
    api.messaging.send.mockRejectedValue(new ApiError(400, { code: 'reply_target_invalid' }));
    await openRoom(api);

    await chooseAction(user, 'parent', 'Reply');
    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'late answer{Enter}');

    expect(await screen.findByText(/no longer exists/)).toBeInTheDocument();
    expect(screen.queryByText(/Replying to/)).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue('late answer');
  });
});

describe('editing (spec §2.5.4)', () => {
  it('INV81_the_author_edits_in_the_composer_and_the_message_gets_an_edited_marker', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', [mine({ id: 7, text: 'teh plan' })]);
    api.messaging.edit.mockResolvedValue(mine({ id: 7, text: 'the plan', editedAt: '2026-01-01T10:05:00Z' }));
    await openRoom(api);
    expect(screen.queryByText('edited')).not.toBeInTheDocument();

    await chooseAction(user, 'teh plan', 'Edit');
    const input = screen.getByRole('textbox', { name: 'Message' });
    expect(input).toHaveValue('teh plan');
    expect(screen.getByText('Editing message')).toBeInTheDocument();
    await user.clear(input);
    await user.type(input, 'the plan');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(api.messaging.edit).toHaveBeenCalledWith(ROOM_CONVERSATION, 7, 'the plan');
    expect(await screen.findByText('the plan')).toBeInTheDocument();
    expect(screen.getByText('edited')).toBeInTheDocument();
    expect(input).toHaveValue(''); // the draft is restored (empty) after saving
  });

  it('INV81_an_edit_pushed_by_the_hub_shows_the_new_text_and_the_marker', async () => {
    const api = roomApi('Member', [theirs({ id: 7, text: 'before' })]);
    const hub = await openRoom(api);

    act(() => hub.emit('MessageEdited', theirs({ id: 7, text: 'after', editedAt: '2026-01-01T10:05:00Z' })));

    expect(await screen.findByText('after')).toBeInTheDocument();
    expect(screen.queryByText('before')).not.toBeInTheDocument();
    expect(screen.getByText('edited')).toBeInTheDocument();
  });

  it('INV81_only_the_author_is_offered_Edit', async () => {
    const user = userEvent.setup();
    await openRoom(roomApi('Owner', [theirs({ id: 1, text: 'bobs words' }), mine({ id: 2, text: 'my words' })]));

    await user.click(within(rowOf('bobs words')).getByRole('button', { name: /Actions for the message/ }));
    expect(screen.queryByRole('menuitem', { name: 'Edit' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');

    await user.click(within(rowOf('my words')).getByRole('button', { name: /Actions for the message/ }));
    expect(screen.getByRole('menuitem', { name: 'Edit' })).toBeInTheDocument();
  });

  it('Escape leaves edit mode and restores the unsent draft', async () => {
    const user = userEvent.setup();
    await openRoom(roomApi('Member', [mine({ id: 7, text: 'old text' })]));
    const input = screen.getByRole('textbox', { name: 'Message' });
    await user.type(input, 'half-written');

    await chooseAction(user, 'old text', 'Edit');
    expect(input).toHaveValue('old text');
    await user.keyboard('{Escape}');

    expect(input).toHaveValue('half-written');
    expect(screen.queryByText('Editing message')).not.toBeInTheDocument();
  });
});

describe('deleting (spec §2.5.5)', () => {
  async function menuItems(user: ReturnType<typeof userEvent.setup>, text: string): Promise<string[]> {
    await user.click(within(rowOf(text)).getByRole('button', { name: /Actions for the message/ }));
    const names = screen.getAllByRole('menuitem').map((item) => item.textContent ?? '');
    await user.keyboard('{Escape}');
    return names;
  }

  it('INV82_a_member_may_delete_only_their_own_messages_in_a_room', async () => {
    const user = userEvent.setup();
    await openRoom(roomApi('Member', [theirs({ id: 1, text: 'bobs words' }), mine({ id: 2, text: 'my words' })]));

    expect(await menuItems(user, 'my words')).toContain('Delete');
    expect(await menuItems(user, 'bobs words')).not.toContain('Delete');
  });

  it('INV64_INV82_a_room_admin_may_delete_other_peoples_messages', async () => {
    const user = userEvent.setup();
    await openRoom(roomApi('Admin', [theirs({ id: 1, text: 'bobs words' })]));
    expect(await menuItems(user, 'bobs words')).toContain('Delete');
  });

  it('INV64_INV82_the_room_owner_may_delete_other_peoples_messages', async () => {
    const user = userEvent.setup();
    await openRoom(roomApi('Owner', [theirs({ id: 1, text: 'bobs words' })]));
    expect(await menuItems(user, 'bobs words')).toContain('Delete');
  });

  it('INV82_INV43_a_personal_chat_has_no_admins_only_the_author_may_delete', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    api.messaging.history.mockResolvedValue({
      messages: [
        message({ id: 2, conversationId: 'c-direct-u-bob', authorId: 'u-alice', authorName: 'alice', text: 'from me' }),
        message({ id: 1, conversationId: 'c-direct-u-bob', authorId: 'u-bob', authorName: 'bob', text: 'from bob' }),
      ],
      nextBefore: null,
    });
    renderApp(api, '/direct/u-bob');
    await screen.findByRole('list', { name: 'Messages' });

    expect(await menuItems(user, 'from me')).toContain('Delete');
    expect(await menuItems(user, 'from bob')).not.toContain('Delete');
  });

  it('deleting asks for confirmation, calls the API and removes the message', async () => {
    const user = userEvent.setup();
    const api = roomApi('Admin', [theirs({ id: 1, text: 'rude message' }), theirs({ id: 2, text: 'fine message' })]);
    await openRoom(api);

    await chooseAction(user, 'rude message', 'Delete');
    const dialog = await screen.findByRole('dialog', { name: 'Delete message' });
    expect(api.messaging.remove).not.toHaveBeenCalled();
    await user.click(within(dialog).getByRole('button', { name: 'Delete' }));

    expect(api.messaging.remove).toHaveBeenCalledWith(ROOM_CONVERSATION, 1);
    await waitFor(() => expect(screen.queryByText('rude message')).not.toBeInTheDocument());
    expect(screen.getByText('fine message')).toBeInTheDocument();
  });

  it('a delete the server refuses keeps the message and says why', async () => {
    const user = userEvent.setup();
    const api = roomApi('Admin', [theirs({ id: 1, text: 'protected' })]);
    api.messaging.remove.mockRejectedValue(new ApiError(403, { code: 'message_delete_forbidden' }));
    await openRoom(api);

    await chooseAction(user, 'protected', 'Delete');
    await user.click(within(await screen.findByRole('dialog', { name: 'Delete message' })).getByRole('button', { name: 'Delete' }));

    expect(await screen.findByText('You are not allowed to delete this message.')).toBeInTheDocument();
    expect(screen.getByText('protected')).toBeInTheDocument();
  });

  it('a message deleted by someone else disappears live', async () => {
    const api = roomApi('Member', [theirs({ id: 1, text: 'going away' }), theirs({ id: 2, text: 'staying' })]);
    const hub = await openRoom(api);

    act(() => hub.emit('MessageDeleted', { conversationId: ROOM_CONVERSATION, messageId: 1 }));

    await waitFor(() => expect(screen.queryByText('going away')).not.toBeInTheDocument());
    expect(screen.getByText('staying')).toBeInTheDocument();
  });
});

describe('live messages', () => {
  it('a pushed message appears, once, even when the same message arrives twice', async () => {
    const hub = await openRoom(roomApi('Member', [theirs({ id: 1, text: 'first' })]));

    act(() => hub.emit('MessagePosted', theirs({ id: 2, text: 'pushed' })));
    act(() => hub.emit('MessagePosted', theirs({ id: 2, text: 'pushed' })));

    expect(await screen.findAllByText('pushed')).toHaveLength(1);
  });

  it('a message for another conversation is ignored', async () => {
    const hub = await openRoom(roomApi('Member', [theirs({ id: 1, text: 'first' })]));
    act(() => hub.emit('MessagePosted', message({ id: 2, conversationId: 'c-other', text: 'elsewhere' })));
    expect(screen.queryByText('elsewhere')).not.toBeInTheDocument();
  });

  it('pushes missed while the hub was down are caught up after the reconnect', async () => {
    const api = roomApi('Member', [theirs({ id: 1, text: 'first' })]);
    const hub = await openRoom(api);

    api.messaging.history.mockResolvedValue({ messages: [theirs({ id: 2, text: 'missed' }), theirs({ id: 1, text: 'first' })], nextBefore: null });
    act(() => hub.reconnect());

    expect(await screen.findByText('missed')).toBeInTheDocument();
  });

  it('a direct chat subscribes to its conversation, so it receives live messages', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    renderApp(api, '/direct/u-bob', hub);
    await screen.findByRole('list', { name: 'Messages' });

    expect(hub.joinConversation).toHaveBeenCalledWith('c-direct-u-bob');
  });

  it('timestamps, grouping and long text: a follow-up by the same author shares the header and long words wrap', async () => {
    const long = 'x'.repeat(500);
    await openRoom(
      roomApi('Member', [
        theirs({ id: 1, text: 'one', createdAt: '2026-03-01T10:00:00Z' }),
        theirs({ id: 2, text: long, createdAt: '2026-03-01T10:01:00Z' }),
      ]),
    );
    const list = screen.getByRole('list', { name: 'Messages' });
    expect(within(list).getAllByText('bob')).toHaveLength(1); // one header for the group
    expect(screen.getByText(long)).toHaveClass('prose-wrap');
    expect(within(list).getAllByRole('separator')).toHaveLength(1); // the day separator
  });
});

describe('sending and the 3 KB limit (INV-10)', () => {
  function setText(value: string) {
    fireEvent.change(screen.getByRole('textbox', { name: 'Message' }), { target: { value } });
  }

  it('INV10_text_that_is_short_in_characters_but_over_3072_bytes_is_blocked_with_feedback', async () => {
    await openRoom(roomApi('Member', []));
    const text = '€'.repeat(1025); // 1025 characters, 3075 bytes
    setText(text);

    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
    expect(screen.getByText('3 bytes over the 3,072-byte limit. Shorten the message.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeInvalid();
  });

  it('INV10_exactly_3072_bytes_is_accepted_and_is_sent', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    await openRoom(api);
    setText('€'.repeat(1024));

    expect(screen.getByText('3,072 / 3,072 bytes')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Send' }));
    expect(api.messaging.send).toHaveBeenCalledWith(ROOM_CONVERSATION, { text: '€'.repeat(1024) });
  });

  it('the byte counter stays out of the way for ordinary messages', async () => {
    await openRoom(roomApi('Member', []));
    setText('hello');
    expect(screen.queryByText(/bytes/)).not.toBeInTheDocument();
  });

  it('Enter sends, Shift+Enter adds a new line, and the sent message is shown', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    api.messaging.send.mockResolvedValue(mine({ id: 1, text: 'line one\nline two' }));
    await openRoom(api);

    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'line one{Shift>}{Enter}{/Shift}line two{Enter}');

    expect(api.messaging.send).toHaveBeenCalledTimes(1);
    expect(api.messaging.send).toHaveBeenCalledWith(ROOM_CONVERSATION, { text: 'line one\nline two' });
    expect(await screen.findByText(/line one/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue('');
  });

  it('a blank message is not sent', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    await openRoom(api);
    await user.type(screen.getByRole('textbox', { name: 'Message' }), '   {Enter}');
    expect(api.messaging.send).not.toHaveBeenCalled();
  });
});

describe('attachments (spec §2.6)', () => {
  beforeEach(() => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: (f: File) => `blob:test/${f.name}`, revokeObjectURL: () => {} }));
  });
  afterEach(() => vi.unstubAllGlobals());

  function paste(files: File[]) {
    fireEvent.paste(screen.getByRole('textbox', { name: 'Message' }), { clipboardData: { files, getData: () => '' } });
  }

  it('INV11_a_pasted_image_is_staged_with_its_name_size_and_comment_and_uploaded_before_the_message', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    api.attachments.upload.mockResolvedValue(attachment({ id: 'a-77', fileName: 'shot.png', isImage: true, sizeBytes: 2048, contentType: 'image/png' }));
    api.messaging.send.mockResolvedValue(
      mine({ id: 3, text: null, attachments: [attachment({ id: 'a-77', fileName: 'shot.png', isImage: true, sizeBytes: 2048, comment: 'the bug' })] }),
    );
    await openRoom(api);

    paste([fileOf('shot.png', 2048, PngHead)]);

    const staged = await screen.findByRole('list', { name: 'Attachments to send' });
    expect(within(staged).getByText('shot.png')).toBeInTheDocument();
    expect(within(staged).getByText('(2.0 KB)')).toBeInTheDocument();
    await user.type(within(staged).getByRole('textbox', { name: 'Comment for shot.png' }), 'the bug');
    await user.click(screen.getByRole('button', { name: 'Send' }));

    await waitFor(() => expect(api.messaging.send).toHaveBeenCalled());
    expect(api.attachments.upload).toHaveBeenCalledWith(ROOM_CONVERSATION, expect.objectContaining({ name: 'shot.png' }), 'the bug', expect.any(AbortSignal));
    expect(api.messaging.send).toHaveBeenCalledWith(ROOM_CONVERSATION, { attachmentIds: ['a-77'] });
    expect(await screen.findByRole('img', { name: 'shot.png' })).toHaveAttribute('src', '/api/attachments/a-77');
    expect(screen.getByText('the bug')).toBeInTheDocument();
    expect(screen.queryByRole('list', { name: 'Attachments to send' })).not.toBeInTheDocument();
  });

  it('INV11_the_comment_of_a_file_that_is_already_uploaded_cannot_be_edited_and_a_retry_does_not_upload_it_again', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    api.attachments.upload.mockResolvedValue(attachment({ id: 'a-5', fileName: 'shot.png', isImage: true, contentType: 'image/png' }));
    api.messaging.send.mockRejectedValueOnce(new ApiError(503, { code: 'unavailable' }));
    api.messaging.send.mockResolvedValue(mine({ id: 9, text: null, attachments: [attachment({ id: 'a-5', fileName: 'shot.png' })] }));
    await openRoom(api);
    paste([fileOf('shot.png', 2048, PngHead)]);
    await screen.findByRole('list', { name: 'Attachments to send' });

    await user.click(screen.getByRole('button', { name: 'Send' }));
    await waitFor(() => expect(api.messaging.send).toHaveBeenCalledTimes(1));
    expect(screen.getByRole('textbox', { name: 'Comment for shot.png' })).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'Send' }));
    await waitFor(() => expect(api.messaging.send).toHaveBeenCalledTimes(2));
    expect(api.attachments.upload).toHaveBeenCalledTimes(1);
  });

  it('a_send_that_fails_without_an_answer_warns_that_it_may_have_been_delivered_and_re_reads_the_chat', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    api.messaging.send.mockRejectedValue(new TypeError('Failed to fetch'));
    await openRoom(api);
    const before = api.messaging.history.mock.calls.length;

    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'hello{Enter}');

    expect(await screen.findByText(/may have been delivered/)).toBeInTheDocument();
    await waitFor(() => expect(api.messaging.history.mock.calls.length).toBeGreaterThan(before));
  });

  it('a_paste_while_a_send_is_under_way_is_ignored', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    let release: (m: MessageDto) => void = () => {};
    api.messaging.send.mockReturnValue(new Promise<MessageDto>((resolve) => (release = resolve)));
    await openRoom(api);
    await user.type(screen.getByRole('textbox', { name: 'Message' }), 'hello{Enter}');
    await waitFor(() => expect(api.messaging.send).toHaveBeenCalled());

    paste([fileOf('late.png', 2048, PngHead)]);
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(screen.queryByRole('list', { name: 'Attachments to send' })).not.toBeInTheDocument();
    await act(async () => release(mine({ id: 4, text: 'hello' })));
  });

  it('INV11_a_4_MB_image_is_refused_with_the_limit_in_the_message_and_nothing_is_staged', async () => {
    await openRoom(roomApi('Member', []));
    paste([fileOf('big.png', 4 * 1024 * 1024, PngHead)]);

    expect(await screen.findByRole('alert')).toHaveTextContent('“big.png” is larger than the 3.0 MB limit for images.');
    expect(screen.queryByRole('list', { name: 'Attachments to send' })).not.toBeInTheDocument();
  });

  it('INV12_a_21_MB_file_is_refused_with_the_limit_in_the_message', async () => {
    const user = userEvent.setup({ applyAccept: false });
    await openRoom(roomApi('Member', []));
    await user.upload(screen.getByLabelText('Choose files to attach'), fileOf('video.mp4', Limits.MaxFileBytes + 1));

    expect(await screen.findByRole('alert')).toHaveTextContent('“video.mp4” is larger than the 20.0 MB limit for files.');
  });

  it('pasting text is left to the browser: nothing is staged', async () => {
    await openRoom(roomApi('Member', []));
    paste([]);
    expect(screen.queryByRole('list', { name: 'Attachments to send' })).not.toBeInTheDocument();
  });

  it('a file picked with the Attach button is staged, can be removed, and its upload failure is shown on the item', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', []);
    api.attachments.upload.mockRejectedValue(new ApiError(413, { code: 'file_too_large' }));
    await openRoom(api);

    await user.upload(screen.getByLabelText('Choose files to attach'), fileOf('notes.txt', 100));
    const staged = await screen.findByRole('list', { name: 'Attachments to send' });
    await user.click(screen.getByRole('button', { name: 'Send' }));

    expect(await within(staged).findByRole('alert')).toHaveTextContent('A file is larger than the 20.0 MB limit.');
    expect(api.messaging.send).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Remove notes.txt' }));
    expect(screen.queryByRole('list', { name: 'Attachments to send' })).not.toBeInTheDocument();
  });

  it('a file attachment is a download card with name, size and comment', async () => {
    await openRoom(
      roomApi('Member', [theirs({ id: 1, text: null, attachments: [attachment({ id: 'a-9', fileName: 'spec.pdf', sizeBytes: 3 * 1024 * 1024, comment: 'v3' })] })]),
    );
    const link = screen.getByRole('link', { name: 'spec.pdf' });
    expect(link).toHaveAttribute('href', '/api/attachments/a-9');
    expect(link).toHaveAttribute('download', 'spec.pdf');
    expect(screen.getByText('3.0 MB')).toBeInTheDocument();
    expect(screen.getByText('v3')).toBeInTheDocument();
  });
});

describe('losing access (INV-51, INV-52, INV-68)', () => {
  const withImage = () => theirs({ id: 1, text: 'look', attachments: [attachment({ id: 'a-1', fileName: 'cat.png', isImage: true, contentType: 'image/png' })] });

  it('INV68_a_404_on_refresh_removes_messages_images_and_download_links_and_stops_fetching', async () => {
    const api = roomApi('Member', [
      withImage(),
      theirs({ id: 2, text: null, attachments: [attachment({ id: 'a-2', fileName: 'secret.pdf' })] }),
    ]);
    await openRoom(api);
    expect(screen.getByRole('img', { name: 'cat.png' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'secret.pdf' })).toBeInTheDocument();

    api.messaging.history.mockRejectedValue(new ApiError(404, { code: 'conversation_not_found' }));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    expect(await screen.findByText('You no longer have access to this conversation.')).toBeInTheDocument();
    expect(screen.queryByRole('img', { name: 'cat.png' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'secret.pdf' })).not.toBeInTheDocument();
    expect(screen.queryByText('look')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeDisabled();

    const calls = api.messaging.history.mock.calls.length;
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(api.messaging.history.mock.calls.length).toBe(calls); // no further fetches
  });

  it('INV68_a_revoked_view_can_check_again_because_a_404_may_have_been_a_transient_server_fault', async () => {
    const user = userEvent.setup();
    const api = roomApi('Member', [withImage()]);
    await openRoom(api);
    api.messaging.history.mockRejectedValueOnce(new ApiError(404, { code: 'conversation_not_found' }));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await screen.findByText('You no longer have access to this conversation.');

    await user.click(screen.getByRole('button', { name: 'Check again' }));

    expect(await screen.findByText('look')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeEnabled();
  });

  it('INV51_an_image_that_fails_to_load_is_replaced_and_access_is_checked_at_once', async () => {
    const api = roomApi('Member', [withImage()]);
    await openRoom(api);
    const calls = api.messaging.history.mock.calls.length;

    api.messaging.history.mockRejectedValue(new ApiError(404, { code: 'conversation_not_found' }));
    fireEvent.error(screen.getByRole('img', { name: 'cat.png' }));

    expect(await screen.findByText('You no longer have access to this conversation.')).toBeInTheDocument();
    expect(api.messaging.history.mock.calls.length).toBeGreaterThan(calls);
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
  });

  it('INV70_INV68_a_room_deleted_while_open_clears_the_view', async () => {
    const api = roomApi('Member', [withImage()]);
    const hub = await openRoom(api);

    act(() => hub.emit('ConversationDeleted', { conversationId: ROOM_CONVERSATION }));

    expect(await screen.findByText('Room not available')).toBeInTheDocument();
    expect(screen.queryByRole('img', { name: 'cat.png' })).not.toBeInTheDocument();
  });

  it('INV41_a_frozen_chat_keeps_the_history_and_attachments_but_disables_every_write', async () => {
    const api = createFakeApi(alice);
    api.messaging.openDirect.mockResolvedValue(directChat('u-bob', 'readonly'));
    api.messaging.history.mockResolvedValue({
      messages: [
        message({ id: 2, conversationId: 'c-direct-u-bob', authorId: 'u-alice', authorName: 'alice', text: 'mine' }),
        message({ id: 1, conversationId: 'c-direct-u-bob', text: 'pic', attachments: [attachment({ id: 'a-5', fileName: 'p.png', isImage: true })] }),
      ],
      nextBefore: null,
    });
    renderApp(api, '/direct/u-bob');

    expect(await screen.findByRole('img', { name: 'p.png' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeDisabled();
    // No message action is offered in a read-only chat (ADR-0029 §4).
    expect(screen.queryByRole('button', { name: /Actions for the message/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
    expect(api.messaging.send).not.toHaveBeenCalled();
  });
});

describe('presence in a personal chat (spec §2.2, INV-04)', () => {
  it('INV04_the_chat_header_follows_online_then_afk_then_offline_pushes', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    api.presence.snapshot.mockResolvedValue({ users: [{ userId: 'u-bob', status: 'online' }] });
    renderApp(api, '/direct/u-bob', hub);

    const heading = await screen.findByRole('heading', { name: 'bob' });
    const header = heading.closest('header')!;
    await waitFor(() => expect(within(header).getByText('online')).toBeInTheDocument());

    act(() => hub.emit('PresenceChanged', { userId: 'u-bob', status: 'afk' }));
    expect(await within(header).findByText('AFK')).toBeInTheDocument();
    expect(within(header).queryByText('online')).not.toBeInTheDocument();

    act(() => hub.emit('PresenceChanged', { userId: 'u-bob', status: 'offline' }));
    expect(await within(header).findByText('offline')).toBeInTheDocument();
  });
});
