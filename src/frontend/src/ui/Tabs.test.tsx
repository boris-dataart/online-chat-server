import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { Tabs } from './Tabs';

const tabs = [
  { id: 'a', label: 'Members', content: <p>members panel</p> },
  { id: 'b', label: 'Admins', content: <p>admins panel</p> },
  { id: 'c', label: 'Settings', content: <p>settings panel</p> },
];

describe('Tabs', () => {
  it('shows the first tab and only its panel, with the ARIA wiring', () => {
    render(<Tabs label="Manage" tabs={tabs} />);

    const first = screen.getByRole('tab', { name: 'Members' });
    expect(first).toHaveAttribute('aria-selected', 'true');
    expect(first).toHaveAttribute('tabindex', '0');
    expect(screen.getByRole('tab', { name: 'Admins' })).toHaveAttribute('tabindex', '-1');
    const panel = screen.getByRole('tabpanel');
    expect(panel).toHaveTextContent('members panel');
    expect(panel).toHaveAttribute('aria-labelledby', first.id);
    expect(first).toHaveAttribute('aria-controls', panel.id);
    expect(screen.queryByText('admins panel')).not.toBeInTheDocument();
  });

  it('arrow keys move and wrap, Home and End jump, focus follows the selection', async () => {
    const user = userEvent.setup();
    render(<Tabs label="Manage" tabs={tabs} />);
    screen.getByRole('tab', { name: 'Members' }).focus();

    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: 'Admins' })).toHaveFocus();
    expect(screen.getByRole('tabpanel')).toHaveTextContent('admins panel');

    await user.keyboard('{End}');
    expect(screen.getByRole('tab', { name: 'Settings' })).toHaveFocus();
    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: 'Members' })).toHaveFocus();
    await user.keyboard('{ArrowLeft}');
    expect(screen.getByRole('tab', { name: 'Settings' })).toHaveFocus();
    await user.keyboard('{Home}');
    expect(screen.getByRole('tab', { name: 'Members' })).toHaveFocus();
  });

  it('clicking selects a tab, and a tab that disappears falls back to the first', async () => {
    const user = userEvent.setup();
    const { rerender } = render(<Tabs label="Manage" tabs={tabs} />);
    await user.click(screen.getByRole('tab', { name: 'Settings' }));
    expect(screen.getByRole('tabpanel')).toHaveTextContent('settings panel');

    rerender(<Tabs label="Manage" tabs={tabs.slice(0, 2)} />);

    expect(screen.getByRole('tab', { name: 'Members' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('tab', { name: 'Settings' })).not.toBeInTheDocument();
  });
});
