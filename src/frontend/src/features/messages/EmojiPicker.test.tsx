import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { Limits } from '../../limits';
import { alice, createFakeApi, createFakeHub, member, renderApp, room, type FakeApi } from '../../test/fakeApi';
import { EmojiPicker } from './EmojiPicker';
import { EmojiColumns, EmojiSet } from './emoji';

describe('Emoji picker', () => {
  it('opens_on_click_with_focus_on_the_first_emoji_and_picking_one_closes_it', async () => {
    const user = userEvent.setup();
    const onPick = vi.fn();
    render(<EmojiPicker onPick={onPick} />);
    const trigger = screen.getByRole('button', { name: 'Insert emoji' });
    expect(trigger).toHaveAttribute('aria-expanded', 'false');

    await user.click(trigger);

    const grid = screen.getByRole('dialog', { name: 'Choose an emoji' });
    expect(trigger).toHaveAttribute('aria-expanded', 'true');
    expect(within(grid).getAllByRole('button')).toHaveLength(EmojiSet.length);
    expect(within(grid).getAllByRole('button')[0]).toHaveFocus();

    await user.click(within(grid).getByRole('button', { name: '🎉' }));

    expect(onPick).toHaveBeenCalledWith('🎉');
    expect(screen.queryByRole('dialog', { name: 'Choose an emoji' })).not.toBeInTheDocument();
  });

  it('arrow_keys_move_through_the_grid_and_Enter_picks', async () => {
    const user = userEvent.setup();
    const onPick = vi.fn();
    render(<EmojiPicker onPick={onPick} />);
    await user.click(screen.getByRole('button', { name: 'Insert emoji' }));

    await user.keyboard('{ArrowRight}{ArrowRight}');
    expect(within(screen.getByRole('dialog')).getAllByRole('button')[2]).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    expect(within(screen.getByRole('dialog')).getAllByRole('button')[2 + EmojiColumns]).toHaveFocus();
    await user.keyboard('{ArrowUp}{ArrowLeft}');
    expect(within(screen.getByRole('dialog')).getAllByRole('button')[1]).toHaveFocus();
    await user.keyboard('{End}');
    expect(within(screen.getByRole('dialog')).getAllByRole('button')[EmojiSet.length - 1]).toHaveFocus();
    await user.keyboard('{Home}{Enter}');

    expect(onPick).toHaveBeenCalledWith(EmojiSet[0]);
  });

  it('arrow_keys_stop_at_the_ends_of_the_grid', async () => {
    const user = userEvent.setup();
    render(<EmojiPicker onPick={() => {}} />);
    await user.click(screen.getByRole('button', { name: 'Insert emoji' }));

    await user.keyboard('{ArrowLeft}{ArrowUp}');

    expect(within(screen.getByRole('dialog')).getAllByRole('button')[0]).toHaveFocus();
  });

  it('Esc_closes_it_and_returns_focus_to_the_button', async () => {
    const user = userEvent.setup();
    render(<EmojiPicker onPick={() => {}} />);
    const trigger = screen.getByRole('button', { name: 'Insert emoji' });
    await user.click(trigger);

    await user.keyboard('{Escape}');

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it('a_click_outside_closes_it_and_the_button_toggles_it', async () => {
    const user = userEvent.setup();
    render(
      <>
        <EmojiPicker onPick={() => {}} />
        <p>elsewhere</p>
      </>,
    );
    const trigger = screen.getByRole('button', { name: 'Insert emoji' });

    await user.click(trigger);
    await user.click(screen.getByText('elsewhere'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await user.click(trigger);
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    await user.click(trigger);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('a_disabled_picker_does_not_open_and_closes_if_it_becomes_disabled_while_open', async () => {
    const user = userEvent.setup();
    const { rerender } = render(<EmojiPicker disabled onPick={() => {}} />);
    await user.click(screen.getByRole('button', { name: 'Insert emoji' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    rerender(<EmojiPicker onPick={() => {}} />);
    await user.click(screen.getByRole('button', { name: 'Insert emoji' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    rerender(<EmojiPicker disabled onPick={() => {}} />);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('every_emoji_is_distinct_so_each_one_has_one_cell', () => {
    expect(new Set(EmojiSet).size).toBe(EmojiSet.length);
  });
});

describe('Emoji in the composer (spec §4.3)', () => {
  function roomApi(): FakeApi {
    const api = createFakeApi(alice);
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'Member' }));
    api.rooms.members.mockResolvedValue([member('u-olga', 'olga', 'Owner'), member('u-alice', 'alice')]);
    return api;
  }
  async function openRoom(api: FakeApi) {
    renderApp(api, '/rooms/r-1', createFakeHub());
    await screen.findByRole('list', { name: 'Messages' });
    return screen.getByRole('textbox', { name: 'Message' }) as HTMLTextAreaElement;
  }
  async function pick(user: ReturnType<typeof userEvent.setup>, emoji: string) {
    await user.click(screen.getByRole('button', { name: 'Insert emoji' }));
    await user.click(within(screen.getByRole('dialog', { name: 'Choose an emoji' })).getByRole('button', { name: emoji }));
  }

  it('inserts_at_the_caret_and_puts_the_caret_after_it', async () => {
    const user = userEvent.setup();
    const input = await openRoom(roomApi());
    fireEvent.change(input, { target: { value: 'ab' } });
    input.setSelectionRange(1, 1);

    await pick(user, '😀');

    expect(input).toHaveValue('a😀b');
    expect(input).toHaveFocus();
    expect(input.selectionStart).toBe('a😀'.length);
    expect(input.selectionEnd).toBe('a😀'.length);
  });

  it('replaces_the_selected_text', async () => {
    const user = userEvent.setup();
    const input = await openRoom(roomApi());
    fireEvent.change(input, { target: { value: 'hello world' } });
    input.setSelectionRange(6, 11);

    await pick(user, '🚀');

    expect(input).toHaveValue('hello 🚀');
  });

  it('INV10_an_emoji_that_would_pass_3072_bytes_is_refused_with_a_notice', async () => {
    const user = userEvent.setup();
    const input = await openRoom(roomApi());
    const full = '€'.repeat(Limits.MaxMessageTextBytes / 3); // exactly 3072 bytes
    fireEvent.change(input, { target: { value: full } });

    await pick(user, '😀');

    expect(input).toHaveValue(full);
    expect(await screen.findByText('There is no room for that emoji: the message is at the size limit.')).toBeInTheDocument();
  });

  it('INV10_an_emoji_that_fits_exactly_is_accepted_and_sent', async () => {
    const user = userEvent.setup();
    const api = roomApi();
    const input = await openRoom(api);
    // 1022 × "€" = 3066 bytes, plus "ab" = 3068; the emoji is 4 bytes: exactly 3072.
    const text = '€'.repeat(1022) + 'ab';
    fireEvent.change(input, { target: { value: text } });
    input.setSelectionRange(text.length, text.length);

    await pick(user, '😀');

    expect(input).toHaveValue(text + '😀');
    expect(screen.queryByText(/no room for that emoji/)).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Send' }));
    expect(api.messaging.send).toHaveBeenCalledWith('c-r-1', { text: text + '😀' });
  });

  it('a_refusal_notice_clears_once_an_emoji_fits_again', async () => {
    const user = userEvent.setup();
    const input = await openRoom(roomApi());
    fireEvent.change(input, { target: { value: '€'.repeat(Limits.MaxMessageTextBytes / 3) } });
    await pick(user, '😀');
    await screen.findByText(/no room for that emoji/);

    fireEvent.change(input, { target: { value: 'short' } });
    await pick(user, '😀');

    expect(screen.queryByText(/no room for that emoji/)).not.toBeInTheDocument();
  });
});
