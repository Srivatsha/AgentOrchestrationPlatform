/**
 * File: ProjectsPage.admin.test.tsx
 * Added 2026-11-13 (build-admin-users). The Projects page's membership-aware states with the client interfaces
 * faked: a user who sees no projects gets an explanation that access follows membership; Show archived
 * opens the archived panel for a user who may restore; and the Members tab appears on a selected project.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { FakeAdminUsersClient, FakePersonaClient, FakeProjectClient } from '@/shared/test/fakeClients';
import type { IDashboardClient } from '@/shared/api/IDashboardClient';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

const PROJECT = { projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active' as const, createdBy: 'u', createdAt: '' };

/** Renders the page at a path over fakes. */
function renderAt(path: string, project: FakeProjectClient, codes: readonly string[] = ALL_CODES) {
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ projectClient: project, dashboardClient, personaClient: new FakePersonaClient(), adminUsersClient: new FakeAdminUsersClient() }}>
        <MemoryRouter initialEntries={[path]}>
          <Routes>
            <Route path="/projects" element={<ProjectsPage />} />
            <Route path="/projects/:projectId" element={<ProjectsPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('ProjectsPage membership states', () => {
  it('explains that access follows membership when no project is visible', async () => {
    renderAt('/projects', new FakeProjectClient([]));
    expect(await screen.findByText('No projects to show')).toBeInTheDocument();
    expect(screen.getByText(/member of/)).toBeInTheDocument();
  });

  it('opens and closes the archived panel through the Status filter for a user who may restore', async () => {
    const project = new FakeProjectClient([PROJECT]);
    renderAt('/projects', project);
    fireEvent.change(await screen.findByRole('combobox', { name: 'Status' }), { target: { value: 'archived' } });
    expect(await screen.findByRole('region', { name: 'Archived projects' })).toBeInTheDocument();
    expect(project.argsOf('listArchivedProjects')).toHaveLength(1);
    fireEvent.change(screen.getByRole('combobox', { name: 'Status' }), { target: { value: 'active' } });
    expect(screen.queryByRole('region', { name: 'Archived projects' })).not.toBeInTheDocument();
  });

  it('does not offer the Status filter without the permission', async () => {
    renderAt('/projects', new FakeProjectClient([PROJECT]), []);
    await screen.findByRole('link', { name: 'Claims' });
    expect(screen.queryByRole('combobox', { name: 'Status' })).not.toBeInTheDocument();
  });

  it('lists Workflows, Members, Runs (7 days) and a Status chip per project', async () => {
    renderAt('/projects', new FakeProjectClient([{ ...PROJECT, workflowCount: 7, memberCount: 3, runs7d: 42 }]));
    const row = (await screen.findByRole('link', { name: 'Claims' })).closest('tr') as HTMLElement;
    expect(['Workflows', 'Members', 'Runs (7 days)', 'Status'].every((h) => screen.getByRole('columnheader', { name: h }))).toBe(true);
    expect(row).toHaveTextContent('7');
    expect(row).toHaveTextContent('3');
    expect(row).toHaveTextContent('42');
    expect(row.querySelector('[data-testid="status-chip"]')).toHaveTextContent('Active');
  });

  it('shows a Members tab on a selected project', async () => {
    renderAt('/projects/p-1', new FakeProjectClient([PROJECT]));
    fireEvent.click(await screen.findByRole('tab', { name: 'Members' }));
    expect(await screen.findByText(/No members yet/)).toBeInTheDocument();
  });
});
