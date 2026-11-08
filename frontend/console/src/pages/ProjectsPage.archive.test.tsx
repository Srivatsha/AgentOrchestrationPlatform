/**
 * File: ProjectsPage.archive.test.tsx
 * Added 2026-11-07 (build-console-module-fixes, G13). The Projects page's Archive action with the client
 * interfaces faked: it asks for confirmation first (nothing is archived on the first click), cancelling
 * archives nothing, and a failed archive is shown as an alert instead of an unhandled rejection.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ClientProvider } from '../clients/ClientProvider';
import { SelectedProjectProvider } from '../projects/ProjectContext';
import { ApiError } from '../api/errors';
import type { IProjectClient } from '../api/IProjectClient';
import type { IDashboardClient } from '../api/IDashboardClient';
import { ALL_CODES, AuthContextTestHarness } from '../auth/testHarness';

vi.mock('../studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

/** Renders the page on /projects/p-1 with a project client whose archive is the given function. */
function renderPage(archiveProject: IProjectClient['archiveProject']) {
  const projectClient = {
    listProjects: vi.fn(async () => [{ projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' }]),
    archiveProject,
  } as unknown as IProjectClient;
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  render(
    <AuthContextTestHarness session={null} permissions={ALL_CODES}>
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

describe('ProjectsPage archive (G13)', () => {
  it('asks first, and cancelling archives nothing', async () => {
    const archive = vi.fn(async () => undefined);
    renderPage(archive);
    fireEvent.click(await screen.findByRole('button', { name: /archive project/i }));
    expect(archive).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Cancel' }));
    expect(archive).not.toHaveBeenCalled();
  });

  it('styles the archive confirm as the danger button', async () => {
    renderPage(vi.fn(async () => undefined));
    fireEvent.click(await screen.findByRole('button', { name: /archive project/i }));
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' })).toHaveClass('btn-danger');
  });

  it('archives after confirmation', async () => {
    const archive = vi.fn(async () => undefined);
    renderPage(archive);
    fireEvent.click(await screen.findByRole('button', { name: /archive project/i }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' }));
    await waitFor(() => expect(archive).toHaveBeenCalledWith('p-1'));
  });

  it('shows a failed archive as an alert', async () => {
    renderPage(vi.fn(async () => { throw new ApiError('Not allowed to archive.', 403, 'forbidden'); }));
    fireEvent.click(await screen.findByRole('button', { name: /archive project/i }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Archive' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not archive the project: Not allowed to archive.');
  });
});
