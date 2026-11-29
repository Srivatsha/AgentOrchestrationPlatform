/**
 * File: RunsPage.test.tsx
 * Added 2026-11-15 (build-console-nav-consolidation). Proves the Runs | Queues tab strip: the default is Runs, the tab is held in
 * the URL, the project scope survives a tab switch and drives the queues server query, `?shared=1` shows only tenant-wide queues
 * (and "All projects" leaves it), a deep link opens the Queues tab, and the permission gating is unchanged (New queue needs
 * `queue.create`; without `runs.view` only the Queues tab is offered).
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { RunsPage } from './RunsPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ALL_CODES, AuthContextTestHarness } from '@/features/auth/testHarness';
import { PERMISSIONS } from '@/features/auth/permissions';
import { makeRun } from '@/shared/test/runFixtures';
import type { IQueueClient, WorkQueueSummary } from '@/shared/api/IQueueClient';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IWorkflowDefinitionClient } from '@/features/studio/api/workflowDefinitionClient';

/** Builds a queue summary owned by `projectId`. */
function queue(name: string, projectId: string | null): WorkQueueSummary {
  return { queueId: `q-${name}`, name, projectId, maxRetries: 3, createdAt: '', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 };
}

/** Shows the current URL so a test can read what the page wrote. */
function UrlProbe() {
  const { pathname, search } = useLocation();
  return <output data-testid="url">{`${pathname}${search}`}</output>;
}

/** Renders the Runs page at `url` with faked clients. */
function renderRuns(url: string, listQueues: IQueueClient['listQueues'], codes: readonly string[] = ALL_CODES) {
  const queueClient = { listQueues, createQueue: vi.fn(), listItems: vi.fn(), requeueItem: vi.fn(), addItem: vi.fn(), getItem: vi.fn(), exportItems: vi.fn() } as IQueueClient;
  const workflowRunReadClient: IWorkflowRunReadClient = {
    listRuns: vi.fn(async () => ({ items: [makeRun()], nextCursor: null })),
    getRunDetail: vi.fn(),
  };
  const projectClient = { listProjects: vi.fn(async () => []) } as unknown as IProjectClient;
  const workflowDefinitionClient = { listWorkflows: vi.fn(async () => []) } as unknown as IWorkflowDefinitionClient;
  return render(
    <AuthContextTestHarness session={null} permissions={codes}>
      <ClientProvider clients={{ queueClient, workflowRunReadClient, projectClient, workflowDefinitionClient }}>
        <MemoryRouter initialEntries={[url]}>
          <UrlProbe />
          <Routes>
            <Route path="/runs" element={<RunsPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('RunsPage tabs', () => {
  it('offers Runs and Queues tabs, with Runs selected by default', async () => {
    renderRuns('/runs', vi.fn(async () => []));
    const tabs = screen.getAllByRole('tab');
    expect(tabs.map((t) => t.textContent)).toEqual(['Runs', 'Work queues']);
    expect(screen.getByRole('tab', { name: 'Runs' })).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByRole('table')).toBeInTheDocument();
  });

  it('opens the Queues tab from a deep link, with the full queues page (list and New queue)', async () => {
    renderRuns('/runs?tab=queues', vi.fn(async () => [queue('invoices', null)]));
    expect(screen.getByRole('tab', { name: 'Work queues' })).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByText('invoices')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /New work queue/ })).toBeInTheDocument();
  });

  it('holds the tab in the URL and keeps the project scope across a tab switch', async () => {
    const listQueues = vi.fn(async () => [queue('claims-q', 'p-1')]);
    renderRuns('/runs?projectId=p-1', listQueues);
    fireEvent.click(screen.getByRole('tab', { name: 'Work queues' }));
    await waitFor(() => expect(listQueues).toHaveBeenCalledWith('p-1'));
    expect(screen.getByTestId('url').textContent).toBe('/runs?projectId=p-1&tab=queues');
    fireEvent.click(screen.getByRole('tab', { name: 'Runs' }));
    expect(screen.getByTestId('url').textContent).toBe('/runs?projectId=p-1&tab=runs');
  });

  it('keeps "All projects" an unscoped queues query', async () => {
    const listQueues = vi.fn(async () => [queue('a', 'p-1'), queue('b', null)]);
    renderRuns('/runs?tab=queues', listQueues);
    expect(await screen.findByText('a')).toBeInTheDocument();
    expect(screen.getByText('b')).toBeInTheDocument();
    expect(listQueues).toHaveBeenLastCalledWith(null);
  });

  it('shows only tenant-wide queues for ?shared=1, and "All projects" leaves that view', async () => {
    const listQueues = vi.fn(async () => [queue('claims-q', 'p-1'), queue('tenant-q', null)]);
    renderRuns('/runs?tab=queues&shared=1', listQueues);
    expect(await screen.findByText('tenant-q')).toBeInTheDocument();
    expect(screen.queryByText('claims-q')).toBeNull();
    expect(screen.getByText('Showing shared work queues (not tied to a project).')).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Current project' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'All projects' }));
    expect(await screen.findByText('claims-q')).toBeInTheDocument();
    expect(screen.getByTestId('url').textContent).toBe('/runs?tab=queues');
  });
});

describe('RunsPage permission gating (unchanged)', () => {
  it('hides New queue without queue.create but still lists queues', async () => {
    renderRuns('/runs?tab=queues', vi.fn(async () => [queue('invoices', null)]), [PERMISSIONS.runsView]);
    expect(await screen.findByText('invoices')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /New work queue/ })).toBeNull();
  });

  it('offers only the Queues tab to a user without runs.view', async () => {
    renderRuns('/runs', vi.fn(async () => [queue('invoices', null)]), []);
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Work queues']);
    expect(await screen.findByText('invoices')).toBeInTheDocument();
  });
});

describe('RunsPage header band (polish part 3)', () => {
  it('draws the Runs | Queues tabs inside the header band of the active tab, with its actions', async () => {
    renderRuns('/runs', vi.fn(async () => []));
    const band = screen.getByRole('banner');
    expect(within(band).getByRole('tablist', { name: 'Runs sections' })).toBeInTheDocument();
    expect(within(band).getByRole('button', { name: 'Refresh' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'Work queues' }));
    await waitFor(() => expect(within(screen.getByRole('banner')).getByRole('heading', { level: 1, name: 'Work queues' })).toBeInTheDocument());
    expect(screen.getAllByRole('tablist')).toHaveLength(1);
  });
});
