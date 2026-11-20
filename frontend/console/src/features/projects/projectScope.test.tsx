/**
 * File: projectScope.test.tsx
 * Added 2026-11-11 (build-project-scoping). Proves the project scope is held in the URL and drives each
 * module's server query: choosing a project re-scopes the Queues and Assets lists; "All projects" is an
 * explicit, unscoped server query (the page shows exactly what the server returned, never a client-side
 * merge); the URL a scope produces restores the same scope on a fresh mount (a reload or deep link); the
 * Projects page no longer opens the first project by itself; and no `localStorage` selection is used.
 */
import type { ReactElement } from 'react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueuesPage } from '@/features/runs/queues/QueuesPage';
import { AssetsPage } from './AssetsPage';
import { ProjectsPage } from './ProjectsPage';
import { DashboardPage } from '@/features/dashboard/DashboardPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import type { IQueueClient, WorkQueueSummary } from '@/shared/api/IQueueClient';
import type { IAssetClient, AssetSummary } from '@/shared/api/IAssetClient';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IDashboardClient } from '@/shared/api/IDashboardClient';

vi.mock('@/features/studio/components/ProjectWorkflowsTab/ProjectWorkflowsTab', () => ({ ProjectWorkflowsTab: () => null }));

const PROJECTS = [
  { projectId: 'p-1', tenantId: 't', name: 'Claims', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' },
  { projectId: 'p-2', tenantId: 't', name: 'Billing', description: 'Invoices', statusCode: 'Active', createdBy: 'u', createdAt: '' },
];

/** Builds a queue summary owned by `projectId`. */
function queue(name: string, projectId: string | null): WorkQueueSummary {
  return { queueId: `q-${name}`, name, projectId, maxRetries: 3, createdAt: '', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 };
}

/** Builds an asset row owned by `projectId`. */
function asset(name: string, projectId: string | null): AssetSummary {
  return { name, projectId, assetTypeName: 'Text', valuePreview: 'v', credentialTargetType: null, credentialScopeName: null, updatedAt: '2026-11-07T00:00:00Z' } as AssetSummary;
}

/** Shows the current URL so a test can read the scope the page wrote. */
function UrlProbe() {
  const { pathname, search } = useLocation();
  return <output data-testid="url">{`${pathname}${search}`}</output>;
}

/** Renders `element` at `url` with the fake clients. */
function renderAt(url: string, path: string, element: ReactElement, clients: Record<string, unknown>) {
  const projectClient = { listProjects: vi.fn(async () => PROJECTS) } as unknown as IProjectClient;
  return render(
    <AuthContextTestHarness session={null} permissions={ALL_CODES}>
      <ClientProvider clients={{ projectClient, ...clients }}>
        <MemoryRouter initialEntries={[url]}>
          <UrlProbe />
          <Routes>
            <Route path={path} element={element} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

/** The selector's options load asynchronously; waits for them and returns the select. */
async function projectSelect(): Promise<HTMLSelectElement> {
  const select = (await screen.findByRole('combobox', { name: 'Current project' })) as HTMLSelectElement;
  await waitFor(() => expect(select.options.length).toBe(3));
  return select;
}

beforeEach(() => {
  cleanup();
  localStorage.clear();
});

describe('project scope in the URL', () => {
  it('re-scopes the Queues server query when the project changes, and All projects is an unscoped server query', async () => {
    // The fake answers per scope, so a client-side merge or filter would show up as a wrong row set.
    const listQueues = vi.fn(async (projectId?: string | null) =>
      projectId === 'p-1' ? [queue('claims-q', 'p-1')] : projectId === 'p-2' ? [queue('billing-q', 'p-2')] : [queue('claims-q', 'p-1'), queue('billing-q', 'p-2'), queue('tenant-q', null)],
    );
    renderAt('/queues', '/queues', <QueuesPage />, { queueClient: { listQueues } as unknown as IQueueClient });

    // Starts as All projects: nothing is selected for the user, and the server is asked without a project.
    const select = await projectSelect();
    expect(select.value).toBe('');
    expect(await screen.findByText('tenant-q')).toBeInTheDocument();
    expect(listQueues).toHaveBeenLastCalledWith(null);

    fireEvent.change(select, { target: { value: 'p-1' } });
    await waitFor(() => expect(listQueues).toHaveBeenLastCalledWith('p-1'));
    expect(await screen.findByText('claims-q')).toBeInTheDocument();
    expect(screen.queryByText('billing-q')).toBeNull();
    expect(screen.getByTestId('url').textContent).toBe('/queues?projectId=p-1');

    fireEvent.change(select, { target: { value: 'p-2' } });
    await waitFor(() => expect(listQueues).toHaveBeenLastCalledWith('p-2'));
    expect(await screen.findByText('billing-q')).toBeInTheDocument();

    // Back to All projects: a fresh unscoped request, and the page shows what the server returned.
    const callsBefore = listQueues.mock.calls.length;
    fireEvent.change(select, { target: { value: '' } });
    await waitFor(() => expect(listQueues.mock.calls.length).toBeGreaterThan(callsBefore));
    expect(listQueues).toHaveBeenLastCalledWith(null);
    expect(await screen.findByText('tenant-q')).toBeInTheDocument();
    expect(screen.getByText('claims-q')).toBeInTheDocument();
    expect(screen.getByText('billing-q')).toBeInTheDocument();
    expect(screen.getByTestId('url').textContent).toBe('/queues');
  });

  it('restores the same scope from the URL on a fresh mount (deep link or refresh)', async () => {
    const listQueues = vi.fn(async (projectId?: string | null) => (projectId === 'p-2' ? [queue('billing-q', 'p-2')] : [queue('other', null)]));
    const first = renderAt('/queues', '/queues', <QueuesPage />, { queueClient: { listQueues } as unknown as IQueueClient });
    fireEvent.change(await projectSelect(), { target: { value: 'p-2' } });
    await waitFor(() => expect(listQueues).toHaveBeenLastCalledWith('p-2'));
    const url = screen.getByTestId('url').textContent ?? '';
    first.unmount();

    listQueues.mockClear();
    renderAt(url, '/queues', <QueuesPage />, { queueClient: { listQueues } as unknown as IQueueClient });
    expect((await projectSelect()).value).toBe('p-2');
    expect(await screen.findByText('billing-q')).toBeInTheDocument();
    expect(listQueues).toHaveBeenCalledWith('p-2');
    expect(listQueues).not.toHaveBeenCalledWith(null);
  });

  it('re-scopes the Assets server query and sends All projects unscoped', async () => {
    const listAssets = vi.fn(async (projectId: string | null | undefined, _sharedOnly: boolean, _page: number, _pageSize: number) => {
      const items = projectId === 'p-1' ? [asset('claims-key', 'p-1')] : [asset('claims-key', 'p-1'), asset('tenant-key', null)];
      return { items, totalCount: items.length };
    });
    renderAt('/assets?projectId=p-1', '/assets', <AssetsPage />, { assetClient: { listAssetsPage: listAssets } as unknown as IAssetClient });
    const select = await projectSelect();
    expect(select.value).toBe('p-1');
    await waitFor(() => expect(listAssets).toHaveBeenLastCalledWith('p-1', false, 1, 25));
    expect(screen.queryByText('tenant-key')).toBeNull();

    fireEvent.change(select, { target: { value: '' } });
    await waitFor(() => expect(listAssets).toHaveBeenLastCalledWith(null, false, 1, 25));
    expect(await screen.findByText('tenant-key')).toBeInTheDocument();
    expect(screen.getByTestId('url').textContent).toBe('/assets');
  });

  it('a project tab on the Projects page fixes its list to that project and shows no selector of its own', async () => {
    // Queues moved to Runs > Queues (build-console-nav-consolidation), so the Assets tab stands in for "a project tab"; the Queues tab is a link.
    const listAssets = vi.fn(async () => ({ items: [asset('claims-key', 'p-1')], totalCount: 1 }));
    renderAt('/projects/p-1?tab=assets', '/projects/:projectId', <ProjectsPage />, {
      assetClient: { listAssetsPage: listAssets } as unknown as IAssetClient,
      dashboardClient: { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient,
    });
    await waitFor(() => expect(listAssets).toHaveBeenCalledWith('p-1', false, 1, 25));
    // One selector only (the Projects page header's), not a second one inside the tab.
    expect(await screen.findAllByRole('combobox', { name: 'Current project' })).toHaveLength(1);
  });
});

describe('Dashboard scope', () => {
  it('re-scopes the summary query from the selector, and All projects asks the server with no project', async () => {
    const summary = {
      runs: { queued: 0, running: 0, paused: 0, completed: 0, failed: 0, cancelled: 0, successRatePercent: 0 },
      approvals: { pendingCount: 0, breachedCount: 0, medianResolutionMinutes: null },
      queues: { newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0, averageProcessingSeconds: null },
      cost: { totalCostUsd: 0, totalPromptTokens: 0, totalCompletionTokens: 0, callCount: 0 },
      agentActivity: { activeSessionCount: 0, totalSessionCountInWindow: 0 },
    };
    const getSummary = vi.fn(async () => summary);
    renderAt('/dashboard?projectId=p-1', '/dashboard', <DashboardPage />, { dashboardClient: { getSummary } as unknown as IDashboardClient });
    const select = await projectSelect();
    expect(select.value).toBe('p-1');
    await waitFor(() => expect(getSummary).toHaveBeenLastCalledWith(7, 'p-1'));
    fireEvent.change(select, { target: { value: '' } });
    await waitFor(() => expect(getSummary).toHaveBeenLastCalledWith(7, null));
    expect(screen.getByTestId('url').textContent).toBe('/dashboard');
  });
});

describe('Projects page selection', () => {
  const dashboardClient = { getProjectMetrics: vi.fn(() => new Promise(() => undefined)) } as unknown as IDashboardClient;
  const queueClient = { listQueues: vi.fn(async () => []) } as unknown as IQueueClient;

  it('does not silently open the first project: bare /projects is All projects and lists them', async () => {
    renderAt('/projects', '/projects', <ProjectsPage />, { dashboardClient, queueClient });
    expect((await projectSelect()).value).toBe('');
    expect(await screen.findByRole('link', { name: 'Claims' })).toHaveAttribute('href', '/projects/p-1');
    expect(screen.getByRole('link', { name: 'Billing' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Project metrics' })).toBeNull();
    expect(screen.getByTestId('url').textContent).toBe('/projects');
  });

  it('choosing a project navigates to its URL, and All projects returns to the list', async () => {
    renderAt('/projects', '/projects/:projectId?', <ProjectsPage />, { dashboardClient, queueClient });
    const select = await projectSelect();
    fireEvent.change(select, { target: { value: 'p-2' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).toBe('/projects/p-2'));
    // The open project is a detail page with its own header, so the selector is a new element: read it again.
    fireEvent.change(await projectSelect(), { target: { value: '' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).toBe('/projects'));
  });

  it('stores nothing in localStorage', async () => {
    renderAt('/projects/p-1', '/projects/:projectId', <ProjectsPage />, { dashboardClient });
    await projectSelect();
    expect(localStorage.getItem('console.selectedProjectId')).toBeNull();
    expect(localStorage.length).toBe(0);
  });
});
