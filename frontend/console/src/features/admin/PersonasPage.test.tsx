/**
 * File: PersonasPage.test.tsx
 * Tests for the redesigned Personas page with `IPersonaClient` and `IAdminUsersClient` faked (never the network): the two tabs on the
 * header band and their URL state; the users-by-personas grid (checks, accessible cell names, assign at once, revoke after a
 * confirmation, the last-Admin 409 and a 403 in plain words, cells keep their old state on failure, search by user); the read-only
 * grid and the no-permission page; and the personas-by-permissions grid (grouping by area, checks, the one explanatory line).
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { PersonasPage } from './PersonasPage';
import { PersonaUserGrid } from './PersonaUserGrid';
import { areaTitle, groupPermissions, permissionLabel, permissionLevel } from './permissionGroups';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { FakeAdminUsersClient, FakePersonaClient } from '@/shared/test/fakeClients';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

const ADMIN = { roleId: 'r1', name: 'Admin', permissionCodes: ['users.manage', 'workflows.author', 'runs.view'] };
const VIEWER = { roleId: 'r2', name: 'Viewer', permissionCodes: ['runs.view', 'newarea.thing'] };
const USERS = [
  { userId: 'u1', displayName: 'Alex Owner', email: 'alex@example.test', personas: [{ personaRoleId: 'r1', name: 'Admin' }], status: 'Active' },
  { userId: 'u2', displayName: 'Bo Chen', email: 'bo@example.test', personas: [], status: 'NoPersona' },
];

/** Renders the page at a URL over recording fakes. */
function renderPage(persona = new FakePersonaClient([ADMIN, VIEWER]), entry = '/personas', codes: readonly string[] = ALL_CODES) {
  const admin = new FakeAdminUsersClient(USERS);
  render(
    <MemoryRouter initialEntries={[entry]}>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ personaClient: persona, adminUsersClient: admin }}>
          <PersonasPage />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
  return { persona, admin };
}

describe('PersonasPage users tab', () => {
  it('shows the heading, the three tabs and a grid with a check where the user holds the persona', async () => {
    renderPage();
    expect(await screen.findByRole('heading', { level: 1, name: 'Personas' })).toBeInTheDocument();
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Users and personas', 'Personas and permissions', 'Approval rule']);
    expect(await screen.findByRole('checkbox', { name: 'Alex Owner: Admin, assigned. Click to revoke' })).toHaveAttribute('data-held', 'true');
    expect(screen.getByRole('checkbox', { name: 'Alex Owner: Viewer, not assigned. Click to assign' })).toHaveAttribute('data-held', 'false');
  });

  it('assigns at once when an unheld cell is clicked, then reloads the users', async () => {
    const { persona, admin } = renderPage();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Bo Chen: Viewer, not assigned. Click to assign' }));
    await waitFor(() => expect(persona.argsOf('assign')).toEqual([['u2', 'r2']]));
    await waitFor(() => expect(admin.argsOf('listUsers').length).toBeGreaterThan(1));
  });

  it('asks before revoking and sends the revoke only after confirming', async () => {
    const { persona } = renderPage();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Alex Owner: Admin, assigned. Click to revoke' }));
    const dialog = await screen.findByRole('dialog');
    expect(persona.argsOf('revoke')).toHaveLength(0);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Revoke persona' }));
    await waitFor(() => expect(persona.argsOf('revoke')).toEqual([['u1', 'r1']]));
  });

  it('cancelling the confirmation revokes nothing', async () => {
    const { persona } = renderPage();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Alex Owner: Admin, assigned. Click to revoke' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    expect(persona.argsOf('revoke')).toHaveLength(0);
  });

  it('explains the last-Admin 409 in plain words and keeps the cell as it was', async () => {
    const persona = new FakePersonaClient([ADMIN, VIEWER]);
    persona.failOn.revoke = new ApiError('Conflict', 409, 'unknown', 'LastAdmin');
    renderPage(persona);
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Alex Owner: Admin, assigned. Click to revoke' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Revoke persona' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('this is the last Admin');
    expect(screen.getByRole('checkbox', { name: 'Alex Owner: Admin, assigned. Click to revoke' })).toHaveAttribute('data-held', 'true');
  });

  it('shows a 403 on assign as an error, never a silent no-op', async () => {
    const persona = new FakePersonaClient([ADMIN, VIEWER]);
    persona.failOn.assign = new ApiError('Forbidden', 403, 'forbidden');
    renderPage(persona);
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Bo Chen: Viewer, not assigned. Click to assign' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('You are not allowed to grant personas');
  });

  it('narrows the users by the search text', async () => {
    renderPage();
    await screen.findByTestId('persona-user-row-u2');
    fireEvent.change(screen.getByLabelText('Search users'), { target: { value: 'bo@' } });
    expect(screen.queryByTestId('persona-user-row-u1')).toBeNull();
    expect(screen.getByTestId('persona-user-row-u2')).toBeInTheDocument();
  });

  it('shows the shared pager under the grid', async () => {
    renderPage();
    await screen.findByTestId('persona-user-grid');
    expect(screen.getByRole('navigation', { name: 'Users pages' })).toBeInTheDocument();
  });

  it('shows a read-only note and no grid to someone who may not manage personas', async () => {
    renderPage(undefined, '/personas', []);
    expect(await screen.findByText(/do not allow assigning or revoking/)).toBeInTheDocument();
    expect(screen.queryByTestId('persona-user-grid')).toBeNull();
  });
});

describe('PersonaUserGrid read-only', () => {
  it('draws the same checks as plain, named text with no buttons', () => {
    render(<PersonaUserGrid users={USERS} personas={[ADMIN, VIEWER]} canManage={false} busyKey={null} onToggle={() => {}} />);
    expect(screen.queryAllByRole('button')).toHaveLength(0);
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
    expect(screen.getByRole('img', { name: 'Alex Owner: Admin, assigned' })).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'Bo Chen: Admin, not assigned' })).toBeInTheDocument();
  });
});

describe('PersonaUserGrid compact layout', () => {
  it('uses ~40px rows, a plain regular-case user cell, a 30% fixed user column and small checkbox buttons', () => {
    render(<PersonaUserGrid users={USERS} personas={[ADMIN, VIEWER]} canManage busyKey={null} onToggle={() => {}} />);
    expect(screen.getByTestId('persona-user-grid').className).toContain('table-fixed');
    expect(screen.getByTestId('persona-user-row-u1').className).toContain('h-10');
    const cell = screen.getAllByTestId('persona-user-cell')[0];
    expect(cell.tagName).toBe('TD');
    expect(cell.className).not.toContain('uppercase');
    expect(cell).toHaveTextContent('Alex Owner');
    expect(cell).toHaveTextContent('alex@example.test');
    const box = screen.getByRole('checkbox', { name: 'Alex Owner: Admin, assigned. Click to revoke' });
    expect(box).toHaveAttribute('aria-checked', 'true');
    expect(box.className).not.toContain('h-4'); // size comes from the shared [role=checkbox] rule (20px)
    expect(screen.getByRole('checkbox', { name: 'Alex Owner: Viewer, not assigned. Click to assign' })).toHaveAttribute('aria-checked', 'false');
  });
});

describe('PersonasPage permissions tab', () => {
  it('is read-only with both explanatory lines and no editing controls besides group toggles', async () => {
    renderPage(undefined, '/personas?tab=permissions');
    expect(await screen.findByText('Built-in personas; changing permissions comes later.')).toBeInTheDocument();
    expect(screen.getByText(/Levels follow today.s rules; separate Tenant Admin and Project Admin permissions come later\./)).toBeInTheDocument();
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
  });

  it('has permissions as rows, personas as columns and groups with counts', async () => {
    renderPage(undefined, '/personas?tab=permissions');
    const grid = await screen.findByTestId('persona-permission-grid');
    expect(within(grid).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Permission', 'Level', 'Admin', 'Viewer']);
    expect(screen.getAllByTestId(/^group-/).map((g) => g.getAttribute('data-testid'))).toEqual(['group-Admin', 'group-Newarea', 'group-Runs', 'group-Workflows']);
    expect(screen.getByRole('button', { name: /^Runs/ })).toHaveTextContent('Runs1');
    expect(screen.getByRole('button', { name: /^Admin/ })).toHaveTextContent('Admin1');
    const row = screen.getByTestId('permission-row-workflows.author');
    expect(within(row).getByText('Author workflows')).toBeInTheDocument();
    expect(within(row).getByText('workflows.author')).toBeInTheDocument();
  });

  it('marks a check where the persona grants the code and a dash where it does not', async () => {
    renderPage(undefined, '/personas?tab=permissions');
    const row = await screen.findByTestId('permission-row-runs.view');
    expect(within(row).getAllByRole('img', { name: 'has permission' })).toHaveLength(2);
    const authorRow = screen.getByTestId('permission-row-workflows.author');
    expect(within(authorRow).getAllByRole('img').map((i) => i.getAttribute('aria-label'))).toEqual(['has permission', 'no permission']);
  });

  it('collapses and expands a group', async () => {
    renderPage(undefined, '/personas?tab=permissions');
    const toggle = await screen.findByRole('button', { name: /^Runs/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByTestId('permission-row-runs.view')).toBeNull();
    fireEvent.click(toggle);
    expect(screen.getByTestId('permission-row-runs.view')).toBeInTheDocument();
  });

  it('shows the level and filters by it', async () => {
    renderPage(undefined, '/personas?tab=permissions');
    const runs = await screen.findByTestId('permission-row-runs.view');
    expect(within(runs).getByText('Project')).toBeInTheDocument();
    expect(within(screen.getByTestId('permission-row-workflows.author')).getByText('Tenant')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Level'), { target: { value: 'Project' } });
    expect(screen.getByTestId('permission-row-runs.view')).toBeInTheDocument();
    expect(screen.queryByTestId('permission-row-workflows.author')).toBeNull();
    fireEvent.change(screen.getByLabelText('Level'), { target: { value: 'Tenant' } });
    expect(screen.queryByTestId('permission-row-runs.view')).toBeNull();
    expect(screen.getByTestId('permission-row-workflows.author')).toBeInTheDocument();
  });

  it('searches permissions by label or code', async () => {
    renderPage(undefined, '/personas?tab=permissions');
    await screen.findByTestId('permission-row-runs.view');
    fireEvent.change(screen.getByLabelText('Search permissions'), { target: { value: 'author workflows' } });
    expect(screen.queryByTestId('permission-row-runs.view')).toBeNull();
    expect(screen.getByTestId('permission-row-workflows.author')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Search permissions'), { target: { value: 'newarea.' } });
    expect(screen.getByTestId('permission-row-newarea.thing')).toBeInTheDocument();
    expect(screen.queryByTestId('permission-row-workflows.author')).toBeNull();
  });

  it('switching tabs shows the other grid', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: 'Personas and permissions' }));
    expect(await screen.findByTestId('persona-permission-grid')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'Users and personas' }));
    expect(await screen.findByTestId('persona-user-grid')).toBeInTheDocument();
  });
});

describe('permission grouping', () => {
  it('maps known prefixes to friendly names and capitalises unknown ones', () => {
    expect(areaTitle('workflows.author')).toBe('Workflows');
    expect(areaTitle('llm.settings.manage')).toBe('AI models');
    expect(areaTitle('personas.manage')).toBe('Admin');
    expect(areaTitle('zebra.go')).toBe('Zebra');
  });

  it('derives labels and levels from codes', () => {
    expect(permissionLabel('agents.publish')).toBe('Publish agents');
    expect(permissionLabel('credentials.hosts.manage')).toBe('Manage credential hosts');
    expect(permissionLabel('newarea.thing')).toBe('Newarea thing');
    expect(areaTitle('audit.read')).toBe('Audit');
    expect(permissionLevel('runs.cancel')).toBe('Project');
    expect(permissionLevel('queues.manage')).toBe('Project');
    expect(permissionLevel('llm.settings.manage')).toBe('Project');
    expect(permissionLevel('project.members.manage')).toBe('Project');
    expect(permissionLevel('agents.publish')).toBe('Tenant');
  });

  it('groups codes under one title, sorted, ignoring duplicates', () => {
    const g = groupPermissions(['users.view', 'personas.manage', 'runs.view', 'runs.view', 'runs.cancel']);
    expect(g.map((x) => x.title)).toEqual(['Admin', 'Runs']);
    expect(g[1].codes).toEqual(['runs.cancel', 'runs.view']);
    expect(g[0].codes).toEqual(['personas.manage', 'users.view']);
  });
});
