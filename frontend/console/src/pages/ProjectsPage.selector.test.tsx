/**
 * File: ProjectsPage.selector.test.tsx
 * Proves the project selector's placement: it renders in the Projects page's own header actions and in the
 * Workflow Studio toolbar slot, and the application header no longer contains one.
 */
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { ProjectDropdown } from '../components/ProjectDropdown';
import { AppHeader } from '../components/chrome/AppHeader';
import { StudioToolbar } from '../studio/components/Toolbar/StudioToolbar';
import { ClientProvider } from '../clients/ClientProvider';
import { SelectedProjectProvider } from '../projects/ProjectContext';
import { AuthContextTestHarness } from '../auth/testHarness';
import type { IProjectClient } from '../api/IProjectClient';
import type { IDashboardClient } from '../api/IDashboardClient';

vi.mock('../studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

const PROJECT = { projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' };
const SESSION = { userId: 'u-1', tenantId: 't', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/**
 * Renders children inside the providers the pages need, with one project available.
 * @param children The tree under test.
 */
function renderWithProviders(children: ReactNode) {
  const projectClient = { listProjects: vi.fn(async () => [PROJECT]) } as unknown as IProjectClient;
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  return render(
    <AuthContextTestHarness session={SESSION} names={{ tenantName: 'Dev', userDisplayName: 'Jane' }}>
      <SelectedProjectProvider>
        <ClientProvider clients={{ projectClient, dashboardClient }}>
          <MemoryRouter initialEntries={['/projects/p-1']}>{children}</MemoryRouter>
        </ClientProvider>
      </SelectedProjectProvider>
    </AuthContextTestHarness>,
  );
}

describe('project selector placement', () => {
  it('renders on the Projects page, and not inside the application header', async () => {
    renderWithProviders(
      <Routes>
        <Route
          path="/projects/:projectId"
          element={
            <>
              <AppHeader />
              <ProjectsPage />
            </>
          }
        />
      </Routes>,
    );
    const select = await screen.findByRole('combobox', { name: 'Current project' });
    expect(select.closest('header.h-header')).toBeNull();
    expect(document.querySelectorAll('select')).toHaveLength(1);
  });

  it('renders on Workflow Studio through the toolbar slot', async () => {
    renderWithProviders(
      <StudioToolbar
        canUndo={false}
        canRedo={false}
        onUndo={() => {}}
        onRedo={() => {}}
        connectMode={false}
        onToggleConnectMode={() => {}}
        blockingIssueCount={0}
        onSaveVersion={() => {}}
        canAuthor
        canStartRun
        publishState={{ kind: 'idle' }}
        onLoadSample={() => {}}
        layoutDirection="horizontal"
        onToggleLayoutDirection={() => {}}
        configDrawerOpen={false}
        onToggleConfigDrawer={() => {}}
        autosaveStatus={{ kind: 'idle' }}
        conflictActive={false}
        hasWorkflow
        onTestRun={() => {}}
        testRunState={{ kind: 'idle' }}
        onPromote={() => {}}
        projectSelector={<ProjectDropdown />}
      />,
    );
    expect(await screen.findByRole('combobox', { name: 'Current project' })).toBeInTheDocument();
  });
});
