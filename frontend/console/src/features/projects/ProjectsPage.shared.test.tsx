/**
 * File: ProjectsPage.shared.test.tsx
 * Added 2026-11-15 (build-console-nav-consolidation). Proves the Projects page's "Shared" entry: it is the first row of the project list
 * (beside the projects, not a project), it opens the Shared page with only tenant-wide assets, that page's Queues tab and a project's
 * Queues tab link to Runs > Queues with the right scope, and the nav scope never reads `shared` as a project id.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ProjectsPage } from './ProjectsPage';
import { SharedItemsPage } from './SharedItemsPage';
import { currentProjectScope } from '@/app/AppShell';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { FakeAssetClient } from '@/shared/test/fakeClients';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IDashboardClient } from '@/shared/api/IDashboardClient';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

const PROJECTS = [
  { projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' },
  { projectId: 'p-2', tenantId: 't', name: 'Billing', description: 'Invoices', statusCode: 'Active', createdBy: 'u', createdAt: '' },
];

/** Builds an asset row owned by `projectId`. */
function asset(name: string, projectId: string | null): AssetSummary {
  return { name, projectId, assetTypeName: 'Text', valuePreview: 'v', credentialTargetType: null, credentialScopeName: null, updatedAt: '2026-11-07T00:00:00Z' } as AssetSummary;
}

/** Renders the Projects routes (list, Shared, one project) at `url`. */
function renderAt(url: string, assets: AssetSummary[] = []) {
  const projectClient = { listProjects: vi.fn(async () => PROJECTS) } as unknown as IProjectClient;
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  const assetClient = new FakeAssetClient(assets);
  return render(
    <AuthContextTestHarness session={null} permissions={ALL_CODES}>
      <ClientProvider clients={{ projectClient, dashboardClient, assetClient }}>
        <MemoryRouter initialEntries={[url]}>
          <Routes>
            <Route path="/projects" element={<ProjectsPage />} />
            <Route path="/projects/shared" element={<SharedItemsPage />} />
            <Route path="/projects/:projectId" element={<ProjectsPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('Projects page "Shared" entry', () => {
  it('lists Shared first, before the projects, linking to the Shared page', async () => {
    renderAt('/projects');
    expect(await screen.findByRole('link', { name: 'Claims' })).toBeInTheDocument();
    const rows = within(screen.getByRole('table')).getAllByRole('row').slice(1);
    expect(rows.map((r) => within(r).getAllByRole('cell')[0].textContent)).toEqual(['Shared', 'Claims', 'Billing']);
    expect(screen.getByRole('link', { name: 'Shared' })).toHaveAttribute('href', '/projects/shared');
  });

  it('shows the Shared entry even when there are no projects', async () => {
    const projectClient = { listProjects: vi.fn(async () => []) } as unknown as IProjectClient;
    render(
      <AuthContextTestHarness session={null} permissions={ALL_CODES}>
        <ClientProvider clients={{ projectClient }}>
          <MemoryRouter initialEntries={['/projects']}>
            <Routes>
              <Route path="/projects" element={<ProjectsPage />} />
            </Routes>
          </MemoryRouter>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
    expect(await screen.findByRole('link', { name: 'Shared' })).toBeInTheDocument();
  });

  it('opens Shared with only the tenant-wide assets, and no project selector', async () => {
    renderAt('/projects/shared', [asset('tenant-key', null), asset('claims-key', 'p-1')]);
    expect(await screen.findByText('tenant-key')).toBeInTheDocument();
    expect(screen.queryByText('claims-key')).toBeNull();
    expect(screen.queryByRole('combobox', { name: 'Current project' })).toBeNull();
    expect(screen.getByRole('link', { name: 'Projects' })).toHaveAttribute('href', '/projects');
  });

  it('links the Shared Queues tab to Runs > Queues filtered to shared', async () => {
    renderAt('/projects/shared?tab=queues');
    expect(await screen.findByRole('link', { name: 'Open shared queues' })).toHaveAttribute('href', '/runs?tab=queues&shared=1');
  });

  it('links a project\'s Queues tab to Runs > Queues filtered to that project', async () => {
    renderAt('/projects/p-1?tab=queues');
    expect(await screen.findByRole('link', { name: 'Open project queues' })).toHaveAttribute('href', '/runs?tab=queues&projectId=p-1');
  });

  it('shows a project\'s Assets tab for a deep link (the /assets redirect target)', async () => {
    renderAt('/projects/p-1?tab=assets', [asset('claims-key', 'p-1')]);
    expect(await screen.findByText('claims-key')).toBeInTheDocument();
  });

  it('never treats "shared" as a project id for the nav scope', () => {
    expect(currentProjectScope('/projects/shared', '?tab=assets')).toBeNull();
    expect(currentProjectScope('/projects/p-1', '')).toBe('p-1');
  });
});
