import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { Modal } from './Modal';

function Host({ onOuterClose, onInnerClose }: { onOuterClose: () => void; onInnerClose: () => void }) {
  const [inner, setInner] = useState(false);
  return (
    <Modal title="Outer" onClose={onOuterClose} footer={<button type="button">Outer footer</button>}>
      <button type="button" onClick={() => setInner(true)}>
        Open inner
      </button>
      {inner ? (
        <Modal
          title="Inner"
          onClose={() => {
            onInnerClose();
            setInner(false);
          }}
        >
          <button type="button">Inner only</button>
        </Modal>
      ) : null}
    </Modal>
  );
}

describe('Modal', () => {
  it('is_a_labelled_modal_dialog_with_a_tooltip_on_its_truncated_title', () => {
    render(
      <Modal title="Manage Room: #a-very-long-room-name" onClose={() => {}}>
        <p>body</p>
      </Modal>,
    );

    const dialog = screen.getByRole('dialog', { name: 'Manage Room: #a-very-long-room-name' });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(within(dialog).getByRole('heading')).toHaveAttribute('title', 'Manage Room: #a-very-long-room-name');
  });

  it('focuses_the_marked_element_else_the_first_focusable_and_gives_focus_back_on_close', async () => {
    const opener = document.createElement('button');
    document.body.append(opener);
    opener.focus();
    const { unmount } = render(
      <Modal title="Pick" onClose={() => {}}>
        <button type="button">first</button>
        <button type="button" data-autofocus>
          preferred
        </button>
      </Modal>,
    );
    expect(screen.getByRole('button', { name: 'preferred' })).toHaveFocus();

    unmount();

    expect(opener).toHaveFocus();
    opener.remove();
  });

  it('Tab_and_Shift_Tab_wrap_inside_the_dialog', async () => {
    const user = userEvent.setup();
    render(
      <Modal title="Trap" onClose={() => {}} footer={<button type="button">Last</button>}>
        <button type="button">First body</button>
      </Modal>,
    );
    const close = screen.getByRole('button', { name: 'Close' });
    expect(close).toHaveFocus(); // first focusable in DOM order is the header's close button

    await user.tab({ shift: true });
    expect(screen.getByRole('button', { name: 'Last' })).toHaveFocus();
    await user.tab();
    expect(close).toHaveFocus();
  });

  it('Esc_and_the_close_button_close_it_but_a_click_on_the_backdrop_does_not', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(
      <Modal title="Form" onClose={onClose}>
        <input aria-label="draft" />
      </Modal>,
    );

    await user.click(screen.getByRole('dialog').parentElement as HTMLElement); // the backdrop
    expect(onClose).not.toHaveBeenCalled();

    await user.keyboard('{Escape}');
    expect(onClose).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'Close' }));
    expect(onClose).toHaveBeenCalledTimes(2);
  });

  it('while_busy_neither_Esc_nor_the_close_button_close_it', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(
      <Modal title="Saving" onClose={onClose} busy>
        <p>working</p>
      </Modal>,
    );

    await user.keyboard('{Escape}');

    expect(onClose).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Close' })).toBeDisabled();
  });

  it('Esc_in_a_dialog_opened_from_another_closes_only_the_inner_one_and_then_the_outer_again', async () => {
    const user = userEvent.setup();
    const onOuterClose = vi.fn();
    const onInnerClose = vi.fn();
    render(<Host onOuterClose={onOuterClose} onInnerClose={onInnerClose} />);

    await user.click(screen.getByRole('button', { name: 'Open inner' }));
    expect(screen.getByRole('dialog', { name: 'Inner' })).toBeInTheDocument();
    await user.keyboard('{Escape}');

    expect(onInnerClose).toHaveBeenCalledTimes(1);
    expect(onOuterClose).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog', { name: 'Inner' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open inner' })).toHaveFocus(); // back where it came from

    await user.keyboard('{Escape}');
    expect(onOuterClose).toHaveBeenCalledTimes(1);
  });

  it('Tab_in_an_inner_dialog_never_reaches_the_outer_one', async () => {
    const user = userEvent.setup();
    render(<Host onOuterClose={() => {}} onInnerClose={() => {}} />);
    await user.click(screen.getByRole('button', { name: 'Open inner' }));
    const inner = screen.getByRole('dialog', { name: 'Inner' });

    await user.tab();
    await user.tab();
    await user.tab();

    expect(inner).toContainElement(document.activeElement as HTMLElement);
  });
});
