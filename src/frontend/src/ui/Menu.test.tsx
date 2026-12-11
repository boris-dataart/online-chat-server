import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Menu } from './Menu';

const actions = (onSelect = vi.fn()) => [
  { label: 'One', onSelect },
  { label: 'Two', onSelect },
  { label: 'Delete', onSelect, danger: true },
];

describe('Menu', () => {
  it('opens_with_focus_on_the_first_item_and_arrows_wrap', async () => {
    const user = userEvent.setup();
    render(<Menu label="Actions" trigger="⋯" actions={actions()} />);
    const trigger = screen.getByRole('button', { name: 'Actions' });
    expect(trigger).toHaveAttribute('aria-expanded', 'false');

    await user.click(trigger);

    expect(trigger).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByRole('menuitem', { name: 'One' })).toHaveFocus();
    await user.keyboard('{ArrowUp}');
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    expect(screen.getByRole('menuitem', { name: 'One' })).toHaveFocus();
  });

  it('ArrowDown_on_the_button_opens_it_and_Esc_closes_it_returning_focus', async () => {
    const user = userEvent.setup();
    render(<Menu label="Actions" trigger="⋯" actions={actions()} />);
    const trigger = screen.getByRole('button', { name: 'Actions' });
    trigger.focus();

    await user.keyboard('{ArrowDown}');
    expect(screen.getByRole('menu', { name: 'Actions' })).toBeInTheDocument();
    await user.keyboard('{Escape}');

    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it('choosing_an_item_runs_it_and_closes_the_menu', async () => {
    const user = userEvent.setup();
    const onSelect = vi.fn();
    render(<Menu label="Actions" trigger="⋯" actions={[{ label: 'Block user', onSelect, danger: true }]} />);

    await user.click(screen.getByRole('button', { name: 'Actions' }));
    await user.click(screen.getByRole('menuitem', { name: 'Block user' }));

    expect(onSelect).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });

  it('a_click_outside_closes_it', async () => {
    const user = userEvent.setup();
    render(
      <>
        <Menu label="Actions" trigger="⋯" actions={actions()} />
        <p>elsewhere</p>
      </>,
    );
    await user.click(screen.getByRole('button', { name: 'Actions' }));

    await user.click(screen.getByText('elsewhere'));

    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });
});

describe('Menu placement', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  /** jsdom has no layout: answer getBoundingClientRect by role. */
  function layout({ trigger, menu, container }: { trigger: { top: number; bottom: number }; menu: number; container?: { top: number; bottom: number } }) {
    vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function (this: Element) {
      const make = (top: number, bottom: number) => ({ top, bottom, left: 0, right: 0, width: 0, height: bottom - top, x: 0, y: top, toJSON: () => ({}) }) as DOMRect;
      if (this.getAttribute('role') === 'menu') return make(0, menu);
      if (this.getAttribute('aria-haspopup') === 'menu') return make(trigger.top, trigger.bottom);
      if (container && this.getAttribute('data-scroll') === 'yes') return make(container.top, container.bottom);
      return make(0, 0);
    });
  }

  async function openIn(scroll = false) {
    const user = userEvent.setup();
    render(
      scroll ? (
        <div data-scroll="yes" style={{ overflowY: 'auto' }}>
          <Menu label="Actions" trigger="⋯" actions={actions()} />
        </div>
      ) : (
        <Menu label="Actions" trigger="⋯" actions={actions()} />
      ),
    );
    await user.click(screen.getByRole('button', { name: 'Actions' }));
    return screen.getByRole('menu');
  }

  it('opens_downward_when_there_is_room_below', async () => {
    layout({ trigger: { top: 10, bottom: 40 }, menu: 120 });

    expect(await openIn()).not.toHaveClass('menuUp');
  });

  it('flips_upward_near_the_bottom_of_the_window', async () => {
    layout({ trigger: { top: 700, bottom: 730 }, menu: 200 }); // jsdom's window is 768px tall

    expect(await openIn()).toHaveClass('menuUp');
  });

  it('flips_upward_when_a_scrolling_ancestor_would_clip_it', async () => {
    layout({ trigger: { top: 250, bottom: 280 }, menu: 150, container: { top: 0, bottom: 300 } });

    expect(await openIn(true)).toHaveClass('menuUp');
  });

  it('stays_downward_when_there_is_even_less_room_above', async () => {
    layout({ trigger: { top: 20, bottom: 50 }, menu: 900 }); // too tall either way: keep the default

    expect(await openIn()).not.toHaveClass('menuUp');
  });
});
