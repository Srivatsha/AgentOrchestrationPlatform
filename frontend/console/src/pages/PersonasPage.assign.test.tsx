/**
 * File: PersonasPage.assign.test.tsx
 * Added by build-console-module-tests. The Personas page's Assign and Revoke flows with `IPersonaClient`
 * faked (never the network): a successful grant and revoke send the trimmed user and chosen persona and
 * show a status; a server 403 on assign or revoke shows as an error alert (never a silent no-op); the
 * last-Admin 409 shows its own explanation; the submit stays disabled until both fields are filled.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { PersonasPage } from './PersonasPage';
import { ClientProvider } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import { FakePersonaClient } from '../test/fakeClients';
import { ALL_CODES, AuthContextTestHarness } from '../auth/testHarness';

/** Renders the page over a recording fake with one persona. */
function renderPage(client: FakePersonaClient) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ personaClient: client }}>
          <PersonasPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

/** Opens the named dialog and fills the user id and persona. */
async function openAndFill(action: 'Assign persona' | 'Revoke persona') {
  await screen.findByText('Admin');
  fireEvent.click(screen.getByRole('button', { name: action }));
  const dialog = screen.getByRole('dialog');
  fireEvent.change(within(dialog).getByLabelText('User ID'), { target: { value: '  user-1  ' } });
  fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: 'r1' } });
  return dialog;
}

describe('PersonasPage assign and revoke', () => {
  it('keeps the submit disabled until a user and a persona are chosen', async () => {
    renderPage(new FakePersonaClient([{ roleId: 'r1', name: 'Admin', permissionCodes: [] }]));
    await screen.findByText('Admin');
    fireEvent.click(screen.getByRole('button', { name: 'Assign persona' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('User ID'), { target: { value: 'u' } });
    expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: 'r1' } });
    expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeEnabled();
  });

  it('grants with the trimmed user id and shows a status', async () => {
    const client = new FakePersonaClient([{ roleId: 'r1', name: 'Admin', permissionCodes: [] }]);
    renderPage(client);
    const dialog = await openAndFill('Assign persona');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Persona granted.');
    expect(client.argsOf('assign')).toEqual([['user-1', 'r1']]);
  });

  it('revokes and shows a status', async () => {
    const client = new FakePersonaClient([{ roleId: 'r1', name: 'Admin', permissionCodes: [] }]);
    renderPage(client);
    const dialog = await openAndFill('Revoke persona');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Persona revoked.');
    expect(client.argsOf('revoke')).toEqual([['user-1', 'r1']]);
  });

  it('shows a server 403 on assign as an error alert and no success status', async () => {
    const client = new FakePersonaClient([{ roleId: 'r1', name: 'Admin', permissionCodes: [] }]);
    client.failOn.assign = new ApiError('You are not allowed to assign personas.', 403, 'forbidden');
    renderPage(client);
    const dialog = await openAndFill('Assign persona');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('You are not allowed to assign personas.');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeEnabled());
  });

  it('shows a server 403 on revoke as an error alert and no success status', async () => {
    const client = new FakePersonaClient([{ roleId: 'r1', name: 'Admin', permissionCodes: [] }]);
    client.failOn.revoke = new ApiError('You are not allowed to revoke personas.', 403, 'forbidden');
    renderPage(client);
    const dialog = await openAndFill('Revoke persona');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('You are not allowed to revoke personas.');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
  });

  it('explains the last-Admin guard on a 409', async () => {
    const client = new FakePersonaClient([{ roleId: 'r1', name: 'Admin', permissionCodes: [] }]);
    client.failOn.revoke = new ApiError('conflict', 409, 'unknown');
    renderPage(client);
    const dialog = await openAndFill('Revoke persona');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent(/zero Admins/);
  });

  it('shows a load failure of the persona list as an alert', async () => {
    const client = new FakePersonaClient();
    client.failOn.listPersonas = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(client);
    expect(await screen.findByRole('alert')).toHaveTextContent('Forbidden');
  });
});
