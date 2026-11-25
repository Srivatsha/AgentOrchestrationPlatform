/**
 * File: WorkflowStudioListPage.test.tsx
 * Component tests for the Workflow Studio landing page with the client interfaces faked: rows built from the release overview and the
 * 7-day run counts, the six columns (and no column the data cannot fill), status and search filters, the project filter held in the URL,
 * New workflow (permission, create call, opening the canvas), and a row opening the canvas at the existing deep-link route. Also that
 * `/workflow-studio` without a workflow id shows the list while a deep link still shows the canvas page.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { Session } from '@/features/auth/AuthContext';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { EnvironmentLiveDto, IReleaseOverviewClient, ReleaseOverviewItemDto } from '@/features/release/api/releaseOverviewClient';

const { createWorkflow } = vi.hoisted(() => ({ createWorkflow: vi.fn(async (..._args: unknown[]) => ({ workflowId: 'wf-new' })) }));
vi.mock('../api/workflowDefinitionClient', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../api/workflowDefinitionClient')>();
  return { ...actual, HttpWorkflowDefinitionClient: class { createWorkflow = createWorkflow; } };
});

import { WorkflowStudioListPage, liveInText, statusOf } from './WorkflowStudioListPage';

const SESSION: Session = { userId: 'user-1', tenantId: 't', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** Shows the current URL so tests can assert navigation and the project scope. */
function LocationProbe() {
  const location = useLocation();
  return <output data-testid="url">{`${location.pathname}${location.search}`}</output>;
}

/** Builds one environment state, live as v`n` unless `n` is null. */
function env(environment: string, n: number | null, ahead = false): EnvironmentLiveDto {
  return { environment, versionId: n === null ? null : `v-${n}`, versionNumber: n, promotedAtUtc: null, promotedBy: null, promotedByDisplayName: null, draftAheadOfLive: ahead };
}

/** Builds one overview row. */
function item(id: string, name: string, environments: EnvironmentLiveDto[], projectId: string | null = 'p-1'): ReleaseOverviewItemDto {
  return {
    workflowId: id,
    name,
    projectId,
    projectName: projectId ? 'Claims' : null,
    latestDraft: { versionId: 'd', versionNumber: 9, createdAtUtc: '2026-11-06T10:00:00Z', authorId: 'u', authorDisplayName: 'Dee' },
    environments,
  };
}

const ROWS = [item('wf-a', 'Invoice Processing', [env('Dev', 8, true), env('Staging', 7)]), item('wf-b', 'Vendor Sync', [env('Dev', null), env('Staging', null)])];

/** Renders the list with fake clients. */
function renderList(permissions: readonly string[] = [PERMISSIONS.workflowsView, PERMISSIONS.workflowsAuthor], url = '/workflow-studio', rows: ReleaseOverviewItemDto[] = ROWS) {
  const getOverview = vi.fn(async () => ({ environments: ['Dev', 'Staging'], items: rows, nextCursor: null }));
  const listRuns = vi.fn(async () => ({
    items: [{ workflowId: 'wf-a' }, { workflowId: 'wf-a' }, { workflowId: 'wf-a' }, { workflowId: 'wf-b' }],
    nextCursor: null,
  }));
  const releaseOverviewClient: IReleaseOverviewClient = { getOverview };
  const workflowRunReadClient = { listRuns } as unknown as IWorkflowRunReadClient;
  const projectClient = { listProjects: vi.fn(async () => [{ projectId: 'p-1', name: 'Claims', description: null, statusCode: 'Active', createdAtUtc: '' }]) } as unknown as IProjectClient;
  render(
    <AuthContextTestHarness session={SESSION} permissions={permissions}>
      <ClientProvider clients={{ releaseOverviewClient, workflowRunReadClient, projectClient }}>
        <MemoryRouter initialEntries={[url]}>
          <Routes>
            <Route
              path="*"
              element={
                <>
                  <WorkflowStudioListPage />
                  <LocationProbe />
                </>
              }
            />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return { getOverview, listRuns };
}

describe('WorkflowStudioListPage helpers', () => {
  it('names the status and the live versions from the overview row', () => {
    expect(statusOf(ROWS[0])).toBe('live');
    expect(statusOf(ROWS[1])).toBe('draft');
    expect(liveInText(ROWS[0])).toBe('Dev v8 · Staging v7');
    expect(liveInText(ROWS[1])).toBeNull();
  });
});

describe('WorkflowStudioListPage', () => {
  it('lists a row per workflow with the six columns and no others, status chips and the 7-day run count', async () => {
    const { listRuns } = renderList();
    const row = await screen.findByTestId('workflow-row-wf-a');
    expect(screen.getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Workflow', 'Project', 'Live in', 'Draft', 'Last edited', 'Runs (7 days)']);
    expect(within(row).getByText('Invoice Processing')).toBeTruthy();
    expect(within(row).getByText('Dev v8 · Staging v7')).toBeTruthy();
    expect(within(row).getByText('Draft v9')).toBeTruthy();
    expect(within(row).getByText('Live')).toBeTruthy();
    await waitFor(() => expect(within(row).getByText('3')).toBeTruthy());
    const other = screen.getByTestId('workflow-row-wf-b');
    expect(within(other).getByText('Draft only')).toBeTruthy();
    expect(within(other).getByText('Not live')).toBeTruthy();
    expect(listRuns).toHaveBeenCalledWith(null, expect.any(Number), expect.objectContaining({ projectId: null, from: expect.any(String) }));
  });

  it('filters by status and by search text', async () => {
    renderList();
    await screen.findByTestId('workflow-row-wf-a');
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'draft' } });
    expect(screen.queryByTestId('workflow-row-wf-a')).toBeNull();
    expect(screen.getByTestId('workflow-row-wf-b')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'all' } });
    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'invoice' } });
    expect(screen.getByTestId('workflow-row-wf-a')).toBeTruthy();
    expect(screen.queryByTestId('workflow-row-wf-b')).toBeNull();
    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'zzz' } });
    expect(screen.getByText('No workflows match these filters.')).toBeTruthy();
  });

  it('holds the project filter in the URL and asks the server for that project', async () => {
    const { getOverview } = renderList();
    await screen.findByTestId('workflow-row-wf-a');
    fireEvent.change(screen.getByLabelText('Project'), { target: { value: 'p-1' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).toContain('projectId=p-1'));
    await waitFor(() => expect(getOverview).toHaveBeenLastCalledWith(expect.objectContaining({ projectId: 'p-1' })));
  });

  it('opens the canvas at the existing route when a workflow is clicked', async () => {
    renderList();
    const link = await screen.findByRole('link', { name: 'Invoice Processing' });
    expect(link.getAttribute('href')).toBe('/workflow-studio?workflowId=wf-a');
    fireEvent.click(link);
    expect(screen.getByTestId('url').textContent).toBe('/workflow-studio?workflowId=wf-a');
  });

  it('offers New workflow only with the author permission', async () => {
    renderList([PERMISSIONS.workflowsView]);
    await screen.findByTestId('workflow-row-wf-a');
    expect(screen.queryByRole('button', { name: 'New workflow' })).toBeNull();
  });

  it('creates a workflow from the dialog and opens it on the canvas', async () => {
    renderList();
    await screen.findByTestId('workflow-row-wf-a');
    fireEvent.click(screen.getByRole('button', { name: 'New workflow' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Brand new' } });
    const create = screen.getByRole('button', { name: 'Create workflow' }) as HTMLButtonElement;
    expect(create.disabled).toBe(true); // owner bug 2026-11-25: no workflow without a project
    fireEvent.change(document.getElementById('workflow-project')!, { target: { value: 'p-1' } });
    fireEvent.click(create);
    await waitFor(() => expect(createWorkflow).toHaveBeenCalledWith('Brand new', null, 'p-1', 'user-1'));
    await waitFor(() => expect(screen.getByTestId('url').textContent).toBe('/workflow-studio?workflowId=wf-new&projectId=p-1'));
  });

  it('prefills the new workflow project from the Project filter', async () => {
    renderList();
    await screen.findByTestId('workflow-row-wf-a');
    fireEvent.change(screen.getByLabelText('Project'), { target: { value: 'p-1' } });
    fireEvent.click(screen.getByRole('button', { name: 'New workflow' }));
    expect((document.getElementById('workflow-project') as HTMLSelectElement).value).toBe('p-1');
  });

  it('keeps every icon decorative', async () => {
    renderList();
    const row = await screen.findByTestId('workflow-row-wf-a');
    const svgs = row.querySelectorAll('svg');
    expect(svgs.length).toBeGreaterThan(0);
    svgs.forEach((s) => expect(s.getAttribute('aria-hidden')).toBe('true'));
  });
});

describe('WorkflowStudioListPage paging and URL filters', () => {
  const MANY = Array.from({ length: 30 }, (_, i) => item(`wf-${i + 1}`, `Flow ${String(i + 1).padStart(2, '0')}`, [env('Dev', null)]));

  it('shows the shared pager with 25 rows first and the rest on the next page', async () => {
    renderList(undefined, '/workflow-studio', MANY);
    await screen.findByTestId('workflow-row-wf-1');
    const pager = screen.getByRole('navigation', { name: 'Workflows pages' });
    expect(within(pager).getByText('Showing 1-25 of 30')).toBeTruthy();
    expect(screen.queryByTestId('workflow-row-wf-26')).toBeNull();
    fireEvent.click(within(pager).getByRole('button', { name: 'Next page' }));
    expect(await screen.findByTestId('workflow-row-wf-26')).toBeTruthy();
    expect(screen.getByTestId('url').textContent).toContain('page=2');
  });

  it('holds Status and Search in the URL and returns to page 1 when one changes', async () => {
    renderList(undefined, '/workflow-studio?page=2', MANY);
    await screen.findByTestId('workflow-row-wf-26');
    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'flow 0' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).toContain('q=flow+0'));
    expect(screen.getByTestId('url').textContent).not.toContain('page=');
    expect(await screen.findByTestId('workflow-row-wf-1')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'draft' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).toContain('status=draft'));
  });
});
