/**
 * File: PersonasPage.assign.test.tsx
 * Added by build-console-module-tests; rewritten 2026-11-13 (build-admin-users). The Personas page's Assign and
 * Revoke flows with `IPersonaClient` and `IAdminUsersClient` faked (never the network): the user is chosen by
 * name (no pasted id); a grant and a revoke send the chosen user and persona and show a status; a server 403
 * shows as an error alert (never a silent no-op); the last-Admin 409 (code LastAdmin) shows its own
 * explanation; the submit stays disabled until both choices are made; and each persona card lists its holders.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { PersonasPage } from './PersonasPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { FakeAdminUsersClient, FakePersonaClient } from '@/shared/test/fakeClients';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

const ADMIN = { roleId: 'r1', name: 'Admin', permissionCodes: [] as string[] };
const VIEWER = { roleId: 'r2', name: 'Viewer', permissionCodes: [] as string[] };
const USERS = [
  { userId: 'u1', displayName: 'Ada Lovelace', email: 'ada@example.test', personas: [{ personaRoleId: 'r1', name: 'Admin' }], status: 'Active' },
  { userId: 'u2', displayName: 'Bo Chen', email: 'bo@example.test', personas: [], status: 'NoPersona' },
];
const HOLDERS = [
  { personaRoleId: 'r1', personaName: 'Admin', holders: [{ userId: 'u1', displayName: 'Ada Lovelace' }] },
  { personaRoleId: 'r2', personaName: 'Viewer', holders: [] },
];

/** Renders the page over recording fakes. */
function renderPage(client: FakePersonaClient, admin = new FakeAdminUsersClient(USERS, HOLDERS)) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ personaClient: client, adminUsersClient: admin }}>
          <PersonasPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

/** Opens the named dialog and chooses the user (by name) and the persona (by id). */
async function openAndFill(action: 'Assign persona' | 'Revoke persona', user: string, persona: string) {
  await screen.findByText('Viewer');
  fireEvent.click(screen.getByRole('button', { name: action }));
  const dialog = screen.getByRole('dialog');
  await within(dialog).findByRole('option', { name: new RegExp(user) });
  fireEvent.change(within(dialog).getByLabelText('User'), { target: { value: USERS.find((u) => u.displayName === user)!.userId } });
  fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: persona } });
  return dialog;
}

describe('PersonasPage assign and revoke', () => {
  it('has no pasted-id field and keeps the submit disabled until a user and a persona are chosen', async () => {
    renderPage(new FakePersonaClient([ADMIN, VIEWER]));
    await screen.findByText('Viewer');
    fireEvent.click(screen.getByRole('button', { name: 'Assign persona' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).queryByLabelText('User ID')).not.toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeDisabled();
    await within(dialog).findByRole('option', { name: /Bo Chen/ });
    fireEvent.change(within(dialog).getByLabelText('User'), { target: { value: 'u2' } });
    expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: 'r2' } });
    expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeEnabled();
  });

  it('grants to the chosen user and shows a status', async () => {
    const client = new FakePersonaClient([ADMIN, VIEWER]);
    renderPage(client);
    const dialog = await openAndFill('Assign persona', 'Bo Chen', 'r2');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Persona granted.');
    expect(client.argsOf('assign')).toEqual([['u2', 'r2']]);
  });

  it('offers only the personas the user holds when revoking, and revokes with a status', async () => {
    const client = new FakePersonaClient([ADMIN, VIEWER]);
    renderPage(client);
    const dialog = await openAndFill('Revoke persona', 'Ada Lovelace', 'r1');
    expect(within(dialog).queryByRole('option', { name: 'Viewer' })).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Persona revoked.');
    expect(client.argsOf('revoke')).toEqual([['u1', 'r1']]);
  });

  it('shows a server 403 on assign as an error alert and no success status', async () => {
    const client = new FakePersonaClient([ADMIN, VIEWER]);
    client.failOn.assign = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(client);
    const dialog = await openAndFill('Assign persona', 'Bo Chen', 'r2');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('You are not allowed to grant personas.');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Grant persona' })).toBeEnabled());
  });

  it('shows a server 403 on revoke as an error alert and no success status', async () => {
    const client = new FakePersonaClient([ADMIN, VIEWER]);
    client.failOn.revoke = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(client);
    const dialog = await openAndFill('Revoke persona', 'Ada Lovelace', 'r1');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('You are not allowed to revoke personas.');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
  });

  it('explains the last-Admin guard on a 409 with code LastAdmin', async () => {
    const client = new FakePersonaClient([ADMIN, VIEWER]);
    client.failOn.revoke = new ApiError('conflict', 409, 'already-resolved', 'LastAdmin');
    renderPage(client);
    const dialog = await openAndFill('Revoke persona', 'Ada Lovelace', 'r1');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent(/last Admin/);
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
  });

  it('shows another 409 with the server message, not the last-Admin text', async () => {
    const client = new FakePersonaClient([ADMIN, VIEWER]);
    client.failOn.assign = new ApiError('Already granted elsewhere.', 409, 'already-resolved');
    renderPage(client);
    const dialog = await openAndFill('Assign persona', 'Bo Chen', 'r2');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Already granted elsewhere.');
  });

  it('shows who holds each persona', async () => {
    renderPage(new FakePersonaClient([ADMIN, VIEWER]));
    const admin = await screen.findByLabelText('Holders of Admin');
    expect(admin).toHaveTextContent('Ada Lovelace');
    expect(screen.getByLabelText('Holders of Viewer')).toHaveTextContent('Nobody');
  });

  it('says the holders are unavailable on a failure instead of showing Nobody', async () => {
    const admin = new FakeAdminUsersClient(USERS, HOLDERS);
    admin.failOn.listPersonaHolders = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(new FakePersonaClient([ADMIN, VIEWER]), admin);
    expect(await screen.findByText(/Could not load who holds each persona/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Holders of Admin')).not.toBeInTheDocument();
  });

  it('shows a load failure of the persona list as an alert', async () => {
    const client = new FakePersonaClient();
    client.failOn.listPersonas = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(client);
    expect(await screen.findByText('Forbidden')).toBeInTheDocument();
  });
});
