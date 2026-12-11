import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/errors';
import { alice, createFakeApi, friend, renderApp, room } from '../test/fakeApi';

const never = () => new Promise<never>(() => {});
const sidebarOf = () => screen.findByRole('complementary', { name: 'Rooms and contacts' });

describe('Loading and failed first loads are not "empty" (rooms and contacts stores)', () => {
  it('the_sidebar_says_Loading_not_"none"_while_the_first_answer_is_pending', async () => {
    const api = createFakeApi(alice);
    api.rooms.mine.mockReturnValue(never());
    api.social.friends.mockReturnValue(never());
    renderApp(api, '/');
    const sidebar = await sidebarOf();

    await waitFor(() => expect(within(sidebar).getAllByText('Loading…').length).toBeGreaterThanOrEqual(3));
    expect(within(sidebar).queryByText('No public rooms joined yet.')).not.toBeInTheDocument();
    expect(within(sidebar).queryByText('No private rooms yet.')).not.toBeInTheDocument();
    expect(within(sidebar).queryByText('No contacts yet.')).not.toBeInTheDocument();
  });

  it('a_failed_first_load_shows_why_with_Try_again_and_the_lists_appear_once_it_works', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.mine.mockRejectedValueOnce(new ApiError(503));
    api.rooms.mine.mockResolvedValue([room({ id: 'r-1', name: 'general', visibility: 'Public' })]);
    renderApp(api, '/');
    const sidebar = await sidebarOf();

    const alerts = await within(sidebar).findAllByRole('alert');
    expect(alerts[0]).toHaveTextContent(/Could not load/);
    expect(within(sidebar).queryByText('No public rooms joined yet.')).not.toBeInTheDocument();

    await user.click(within(sidebar).getAllByRole('button', { name: 'Try again' })[0]!);

    expect(await within(sidebar).findByRole('link', { name: /general/ })).toBeInTheDocument();
    expect(within(sidebar).queryByRole('alert')).not.toBeInTheDocument();
    expect(within(sidebar).getByText('No private rooms yet.')).toBeInTheDocument();
  });

  it('after_a_successful_load_an_empty_list_says_so', async () => {
    renderApp(createFakeApi(alice), '/');
    const sidebar = await sidebarOf();

    expect(await within(sidebar).findByText('No public rooms joined yet.')).toBeInTheDocument();
    expect(within(sidebar).getByText('No contacts yet.')).toBeInTheDocument();
    expect(within(sidebar).queryByText('Loading…')).not.toBeInTheDocument();
  });

  it('the_Contacts_page_shows_one_failure_notice_not_four_and_no_false_empty_texts', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friends.mockRejectedValueOnce(new ApiError(503));
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    renderApp(api, '/contacts');

    const main = await screen.findByRole('region', { name: 'Contacts' });
    const alerts = await within(main).findAllByRole('alert');
    expect(alerts).toHaveLength(1);
    expect(within(main).queryByText('You have no friends yet.')).not.toBeInTheDocument();
    expect(within(main).queryByText('No incoming requests.')).not.toBeInTheDocument();
    expect(within(main).queryByText('You have not blocked anyone.')).not.toBeInTheDocument();

    await user.click(within(main).getByRole('button', { name: 'Try again' }));

    expect(await within(main).findByRole('link', { name: 'Open chat with bob' })).toBeInTheDocument();
    expect(within(main).queryByRole('alert')).not.toBeInTheDocument();
    expect(within(main).getByText('No incoming requests.')).toBeInTheDocument();
  });

  it('the_Private_rooms_page_shows_Loading_then_the_real_empty_texts', async () => {
    const api = createFakeApi(alice);
    let release: (rooms: ReturnType<typeof room>[]) => void = () => {};
    api.rooms.mine.mockReturnValue(new Promise((resolve) => (release = resolve)));
    renderApp(api, '/rooms/private');

    const main = await screen.findByRole('region', { name: 'Private rooms' });
    expect(await within(main).findByText('Loading…')).toBeInTheDocument();
    expect(within(main).queryByText('No pending invitations.')).not.toBeInTheDocument();
    expect(within(main).queryByText('You are not in any private room.')).not.toBeInTheDocument();

    release([]);

    expect(await within(main).findByText('No pending invitations.')).toBeInTheDocument();
    expect(within(main).getByText('You are not in any private room.')).toBeInTheDocument();
    expect(within(main).queryByText('Loading…')).not.toBeInTheDocument();
  });
});
