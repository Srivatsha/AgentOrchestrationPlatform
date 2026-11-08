/**
 * File: ProjectsPage.gating.test.tsx
 * Added 2026-11-08 (build-console-permission-gating). Shown and hidden states for the Projects page's
 * three gated actions (New project, Edit, Archive project): each appears only for a user whose permission
 * matrix row allows it, and with none allowed the page shows a read-only note instead of a toolbar.
 * Permissions are named by action (via `codesFor`), never by code string.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ClientProvider } from '../clients/ClientProvider';
import { SelectedProjectProvider } from '../projects/ProjectContext';
import { AuthContextTestHarness, codesFor } from '../auth/testHarness';
import type { ConsoleAction } from '../auth/permissionMatrix';
import type { IProjectClient } from '../api/IProjectClient';
import type { IDashboardClient } from '../api/IDashboardClient';

vi.mock('../studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

const PROJECT_ACTIONS: ConsoleAction[] = ['project.create', 'project.edit', 'project.archive'];

/** The button each action controls. */
const probe: Record<string, () => HTMLElement | null> = {
  'project.create': () => screen.queryByRole('button', { name: /new project/i }),
  'project.edit': () => screen.queryByRole('button', { name: /^edit$/i }),
  'project.archive': () => screen.queryByRole('button', { name: /archive project/i }),
};

/**
 * Renders the page on /projects/p-1 for a user holding the codes of the given actions.
 * @param allowed The actions the test user may perform.
 */
function renderPage(allowed: ConsoleAction[]) {
  const projectClient = {
    listProjects: vi.fn(async () => [{ projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' }]),
  } as unknown as IProjectClient;
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  render(
    <AuthContextTestHarness session={null} permissions={codesFor(...allowed)}>
      <SelectedProjectProvider>
        <ClientProvider clients={{ projectClient, dashboardClient }}>
          <MemoryRouter initialEntries={['/projects/p-1']}>
            <Routes>
              <Route path="/projects/:projectId" element={<ProjectsPage />} />
            </Routes>
          </MemoryRouter>
        </ClientProvider>
      </SelectedProjectProvider>
    </AuthContextTestHarness>,
  );
}

describe('ProjectsPage permission gating', () => {
  it.each(PROJECT_ACTIONS)('shows %s to a user whose permission allows it, with no read-only note', async (action) => {
    renderPage([action]);
    await screen.findByRole('heading', { name: 'Claims' });
    expect(probe[action]()).toBeInTheDocument();
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
  });

  it.each(PROJECT_ACTIONS)('hides %s from a user whose permission does not allow it', async (action) => {
    renderPage([]);
    await screen.findByRole('heading', { name: 'Claims' });
    expect(probe[action]()).not.toBeInTheDocument();
  });

  it('shows all three actions to a user holding every project permission', async () => {
    renderPage(PROJECT_ACTIONS);
    await screen.findByRole('heading', { name: 'Claims' });
    for (const a of PROJECT_ACTIONS) expect(probe[a]()).toBeInTheDocument();
  });

  it('hides every action and shows a read-only note when none is allowed', async () => {
    renderPage([]);
    await screen.findByRole('heading', { name: 'Claims' });
    for (const a of PROJECT_ACTIONS) expect(probe[a]()).not.toBeInTheDocument();
    expect(screen.queryByRole('toolbar', { name: 'Selected project actions' })).not.toBeInTheDocument();
    expect(screen.getByRole('note')).toHaveTextContent(/do not allow creating, editing or archiving/);
  });
});
