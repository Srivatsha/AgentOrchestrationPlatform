/**
 * File: UsersPage.test.tsx
 * Added 2026-11-13 (build-admin-users). The Users page with the client interfaces faked: the table shows name,
 * email, personas and status; search narrows by name or email; row Assign and Revoke act on that row's user by
 * name (never an id field); a server 403 on the list shows as an error alert (no empty-list look); a 403 on
 * assign and the LastAdmin 409 on revoke show as errors and never as success; and the row actions hide
 * without the persona permissions.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { UsersPage } from './UsersPage';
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

/** Renders the page over recording fakes. */
function renderPage(admin: FakeAdminUsersClient, persona = new FakePersonaClient([ADMIN, VIEWER]), codes: readonly string[] = ALL_CODES) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ adminUsersClient: admin, personaClient: persona }}>
          <UsersPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('UsersPage', () => {
  it('pages a long user list with the shared Pager (25 per page, next page shows the rest)', async () => {
    const many = Array.from({ length: 30 }, (_, i) => ({
      userId: `m${i}`,
      displayName: `Person ${String(i).padStart(2, '0')}`,
      email: `p${i}@example.test`,
      personas: [],
      status: 'NoPersona',
    }));
    renderPage(new FakeAdminUsersClient(many));
    await screen.findByText('Person 00');
    expect(screen.getByRole('navigation', { name: 'Users pages' })).toBeInTheDocument();
    expect(screen.getByText('Showing 1-25 of 30')).toBeInTheDocument();
    expect(screen.queryByText('Person 29')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(await screen.findByText('Person 29')).toBeInTheDocument();
    expect(screen.getByText('Showing 26-30 of 30')).toBeInTheDocument();
  });

  it('shows name, email, personas and status for each user', async () => {
    renderPage(new FakeAdminUsersClient(USERS));
    const ada = (await screen.findByText('Ada Lovelace')).closest('tr')!;
    expect(within(ada).getByText('ada@example.test')).toBeInTheDocument();
    expect(within(ada).getByText('Admin')).toBeInTheDocument();
    expect(within(ada).getByText('Active')).toBeInTheDocument();
    const bo = screen.getByText('Bo Chen').closest('tr')!;
    expect(within(bo).getByText('No persona')).toBeInTheDocument();
    expect(within(bo).getByText('None')).toBeInTheDocument();
  });

  it('searches by name or email through the server query', async () => {
    const admin = new FakeAdminUsersClient(USERS);
    renderPage(admin);
    await screen.findByText('Ada Lovelace');
    fireEvent.change(screen.getByLabelText('Search users'), { target: { value: 'bo@' } });
    await screen.findByText('Bo Chen');
    await new Promise((r) => setTimeout(r, 350));
    expect(screen.queryByText('Ada Lovelace')).not.toBeInTheDocument();
    expect(admin.argsOf('listUsersPage').map((a) => a[0])).toContain('bo@');
  });

  it('shows an empty state for a search with no match', async () => {
    renderPage(new FakeAdminUsersClient(USERS));
    await screen.findByText('Ada Lovelace');
    fireEvent.change(screen.getByLabelText('Search users'), { target: { value: 'zzz' } });
    expect(await screen.findByText('No users match your search')).toBeInTheDocument();
  });

  it('shows a 403 on the list as an error, not an empty list', async () => {
    const admin = new FakeAdminUsersClient(USERS);
    admin.failOn.listUsersPage = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(admin);
    expect(await screen.findByRole('alert')).toHaveTextContent('Only Admins can');
    expect(screen.queryByText('No users yet')).not.toBeInTheDocument();
  });

  it('grants a persona to the row user by name', async () => {
    const persona = new FakePersonaClient([ADMIN, VIEWER]);
    renderPage(new FakeAdminUsersClient(USERS), persona);
    fireEvent.click(await screen.findByRole('button', { name: 'Assign persona to Bo Chen' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('Bo Chen')).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: 'r2' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Persona granted.');
    expect(persona.argsOf('assign')).toEqual([['u2', 'r2']]);
  });

  it('shows a 403 on assign as an error and no success', async () => {
    const persona = new FakePersonaClient([ADMIN, VIEWER]);
    persona.failOn.assign = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(new FakeAdminUsersClient(USERS), persona);
    fireEvent.click(await screen.findByRole('button', { name: 'Assign persona to Bo Chen' }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: 'r2' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Grant persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('not allowed');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
  });

  it('shows the last-Admin guard clearly when revoking the last Admin', async () => {
    const persona = new FakePersonaClient([ADMIN, VIEWER]);
    persona.failOn.revoke = new ApiError('Conflict', 409, 'already-resolved', 'LastAdmin');
    renderPage(new FakeAdminUsersClient(USERS), persona);
    fireEvent.click(await screen.findByRole('button', { name: 'Revoke persona from Ada Lovelace' }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Persona'), { target: { value: 'r1' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('last Admin');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();
  });

  it('disables Revoke for a user with no personas', async () => {
    renderPage(new FakeAdminUsersClient(USERS));
    expect(await screen.findByRole('button', { name: 'Revoke persona from Bo Chen' })).toBeDisabled();
  });

  it('hides the row actions without the persona permissions', async () => {
    renderPage(new FakeAdminUsersClient(USERS), new FakePersonaClient([ADMIN]), []);
    await screen.findByText('Ada Lovelace');
    expect(screen.queryByRole('button', { name: /Assign persona to/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Actions' })).not.toBeInTheDocument();
  });
});
