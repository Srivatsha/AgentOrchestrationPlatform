/**
 * File: ProjectMembers.test.tsx
 * Added 2026-11-13 (build-admin-users). The Members tab and the archived-projects panel with the client
 * interfaces faked: members show by name and persona; Add picks a tenant user by name and a member persona
 * (Admin is not offered); Remove asks first; a 403 on add, remove and restore shows an error alert and never
 * a success; controls hide without the permission; archived projects list with a confirmed Restore.
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { ProjectMembersTab } from './ProjectMembersTab';
import { ArchivedProjectsPanel } from './ArchivedProjectsPanel';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { FakeAdminUsersClient, FakePersonaClient, FakeProjectClient } from '@/shared/test/fakeClients';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

const PERSONAS = [
  { roleId: 'r-admin', name: 'Admin', permissionCodes: [] as string[] },
  { roleId: 'r-author', name: 'Author', permissionCodes: [] as string[] },
  { roleId: 'r-owner', name: 'Project Owner', permissionCodes: [] as string[] },
  { roleId: 'r-operator', name: 'Operator', permissionCodes: [] as string[] },
];
const DIRECTORY = [
  { userId: 'u1', displayName: 'Ada Lovelace' },
  { userId: 'u2', displayName: 'Bo Chen' },
];
const MEMBERS = [{ projectId: 'p1', userId: 'u1', personaRoleId: 'r-owner', addedAt: '' }];

/** Renders the members tab over fakes. */
function renderMembers(project: FakeProjectClient, codes: readonly string[] = ALL_CODES, admin = new FakeAdminUsersClient([], [], DIRECTORY)) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider
          clients={{ projectClient: project, personaClient: new FakePersonaClient(PERSONAS), adminUsersClient: admin }}
        >
          <ProjectMembersTab projectId="p1" />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

/** Chooses a user and persona in the add form. */
async function fillAdd() {
  const form = await screen.findByRole('form', { name: 'Add a member' });
  fireEvent.change(within(form).getByLabelText('User'), { target: { value: 'u2' } });
  fireEvent.change(within(form).getByLabelText('Persona in this project'), { target: { value: 'r-author' } });
  return form;
}

describe('ProjectMembersTab', () => {
  it('lists members by name and persona, and offers only non-members and member personas', async () => {
    renderMembers(new FakeProjectClient([], MEMBERS));
    const row = (await screen.findByText('Ada Lovelace', { selector: 'td' })).closest('tr')!;
    expect(within(row).getByText('Project Owner')).toBeInTheDocument();
    const form = screen.getByRole('form', { name: 'Add a member' });
    expect(within(form).queryByRole('option', { name: 'Ada Lovelace' })).not.toBeInTheDocument();
    expect(within(form).getByRole('option', { name: 'Bo Chen' })).toBeInTheDocument();
    expect(within(form).queryByRole('option', { name: 'Admin' })).not.toBeInTheDocument();
  });

  it('offers the Operator persona in the picker', async () => {
    renderMembers(new FakeProjectClient([], MEMBERS));
    const form = await screen.findByRole('form', { name: 'Add a member' });
    expect(within(form).getByRole('option', { name: 'Operator' })).toBeInTheDocument();
  });

  it('adds the chosen user with the chosen persona', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    renderMembers(project);
    const form = await fillAdd();
    fireEvent.click(within(form).getByRole('button', { name: 'Add member' }));
    await waitFor(() => expect(project.argsOf('addMember')).toEqual([['p1', 'u2', 'r-author']]));
  });

  it('shows a 403 on add as an error alert', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    project.failOn.addMember = new ApiError('Forbidden', 403, 'forbidden');
    renderMembers(project);
    const form = await fillAdd();
    fireEvent.click(within(form).getByRole('button', { name: 'Add member' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('only an Admin or an owner of this project');
  });

  it('shows a 400 on add with the server message', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    project.failOn.addMember = new ApiError('That persona cannot be a project persona.', 400, 'validation');
    renderMembers(project);
    const form = await fillAdd();
    fireEvent.click(within(form).getByRole('button', { name: 'Add member' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('That persona cannot be a project persona.');
  });

  it('asks before removing, then removes', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    renderMembers(project);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Ada Lovelace' }));
    expect(project.argsOf('removeMember')).toEqual([]);
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(project.argsOf('removeMember')).toEqual([['p1', 'u1']]));
  });

  it('shows the server-resolved display name even when the directory does not list the user', async () => {
    const members = [{ projectId: 'p1', userId: 'u9', personaRoleId: 'r-owner', addedAt: '', displayName: 'Cy Server-Named' }];
    renderMembers(new FakeProjectClient([], members));
    expect(await screen.findByText('Cy Server-Named', { selector: 'td' })).toBeInTheDocument();
    expect(screen.queryByText('Unknown user')).not.toBeInTheDocument();
  });

  it('explains a last_project_owner 409 on remove in plain words', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    project.failOn.removeMember = new ApiError('This is the last Project Owner.', 409, 'already-resolved', 'last_project_owner');
    renderMembers(project);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Ada Lovelace' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('must keep at least one Project Owner');
  });

  it('explains a last_project_owner 409 on a persona change in plain words', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    project.failOn.addMember = new ApiError('This is the last Project Owner.', 409, 'already-resolved', 'last_project_owner');
    renderMembers(project);
    const form = await fillAdd();
    fireEvent.click(within(form).getByRole('button', { name: 'Add member' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Make someone else a Project Owner first');
  });

  it('shows a 403 on remove as an error alert', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    project.failOn.removeMember = new ApiError('Forbidden', 403, 'forbidden');
    renderMembers(project);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Ada Lovelace' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not remove the member');
  });

  it('hides Add and Remove without the permission but still lists members', async () => {
    renderMembers(new FakeProjectClient([], MEMBERS), []);
    await screen.findByText('Ada Lovelace', { selector: 'td' });
    expect(screen.queryByRole('form', { name: 'Add a member' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Remove/ })).not.toBeInTheDocument();
  });

  it('shows a load failure as an alert', async () => {
    const project = new FakeProjectClient([], MEMBERS);
    project.failOn.listMembersPage = new ApiError('Not found', 404, 'not-found');
    renderMembers(project);
    expect(await screen.findByRole('alert')).toHaveTextContent('Not found');
  });

  it('shows a directory failure as an alert, keeps members listed and does not claim everyone is a member', async () => {
    const admin = new FakeAdminUsersClient([], [], DIRECTORY);
    admin.failOn.listDirectory = new ApiError('Directory down', 503, 'service-unavailable');
    renderMembers(new FakeProjectClient([], MEMBERS), ALL_CODES, admin);
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the user directory: Directory down');
    expect(screen.getByRole('table', { name: 'Project members' })).toBeInTheDocument();
    expect(screen.queryByText('Everyone is already a member')).not.toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Add a member' })).not.toBeInTheDocument();
  });
});

const ARCHIVED = [{ projectId: 'a1', tenantId: 't', name: 'Old claims', description: 'x', statusCode: 'Archived' as const, createdBy: 'u', createdAt: '' }];

/** Renders the archived panel over a fake project client. */
function renderArchived(project: FakeProjectClient, onRestored = () => undefined, codes: readonly string[] = ALL_CODES) {
  render(
    <MemoryRouter>
      <AuthContextTestHarness session={null} permissions={codes}>
        <ClientProvider clients={{ projectClient: project }}>
          <ArchivedProjectsPanel onRestored={onRestored} />
        </ClientProvider>
      </AuthContextTestHarness>
    </MemoryRouter>,
  );
}

describe('ArchivedProjectsPanel', () => {
  it('pages a long archived list client-side with the shared Pager', async () => {
    const project = new FakeProjectClient();
    project.archived = Array.from({ length: 30 }, (_, i) => ({ ...ARCHIVED[0], projectId: `a${i}`, name: `Old project ${String(i).padStart(2, '0')}` }));
    renderArchived(project);
    await screen.findByText('Old project 00');
    expect(screen.getByRole('navigation', { name: 'Archived projects pages' })).toBeInTheDocument();
    expect(screen.getByText('Showing 1-25 of 30')).toBeInTheDocument();
    expect(screen.queryByText('Old project 25')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(await screen.findByText('Old project 25')).toBeInTheDocument();
  });

  it('lists archived projects and restores after confirmation', async () => {
    const project = new FakeProjectClient();
    project.archived = ARCHIVED;
    let restored = 0;
    renderArchived(project, () => { restored += 1; });
    fireEvent.click(await screen.findByRole('button', { name: 'Restore Old claims' }));
    expect(project.argsOf('restoreProject')).toEqual([]);
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByRole('button', { name: 'Restore' })).not.toHaveClass('btn-danger');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Restore' }));
    await waitFor(() => expect(project.argsOf('restoreProject')).toEqual([['a1']]));
    await waitFor(() => expect(restored).toBe(1));
  });

  it('cancelling restores nothing', async () => {
    const project = new FakeProjectClient();
    project.archived = ARCHIVED;
    renderArchived(project);
    fireEvent.click(await screen.findByRole('button', { name: 'Restore Old claims' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    expect(project.argsOf('restoreProject')).toEqual([]);
  });

  it('shows a 403 on restore as an error and keeps the project listed', async () => {
    const project = new FakeProjectClient();
    project.archived = ARCHIVED;
    project.failOn.restoreProject = new ApiError('Forbidden', 403, 'forbidden');
    let restored = 0;
    renderArchived(project, () => { restored += 1; });
    fireEvent.click(await screen.findByRole('button', { name: 'Restore Old claims' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Restore' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not restore the project');
    expect(restored).toBe(0);
    expect(screen.getByText('Old claims')).toBeInTheDocument();
  });

  it('shows an empty state when nothing is archived and hides Restore without the permission', async () => {
    renderArchived(new FakeProjectClient(), () => undefined, []);
    expect(await screen.findByText('No archived projects')).toBeInTheDocument();
  });

  it('hides Restore without the permission', async () => {
    const project = new FakeProjectClient();
    project.archived = ARCHIVED;
    renderArchived(project, () => undefined, []);
    await screen.findByText('Old claims');
    expect(screen.queryByRole('button', { name: /Restore/ })).not.toBeInTheDocument();
  });
});
