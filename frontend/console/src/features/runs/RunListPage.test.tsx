/**
 * File: RunListPage.test.tsx
 * Component tests for the Execution console's run list with client INTERFACES faked: loading, empty,
 * filtered-empty, error and 403 states; filters held in the URL and sent to the server (no client-side
 * filtering); "All projects" explicit; server paging through the shared Pager (page and size in the URL, offset cursor, reset to page 1 on a filter change); the Start run dialog.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { RunListPage } from './RunListPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { PermissionState } from '@/features/auth/AuthContext';
import { ApiError } from '@/shared/api/errors';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import type { RunSummaryPage } from '@/shared/api/types';
import type { IWorkflowDefinitionClient } from '@/features/studio/api/workflowDefinitionClient';
import type { IVersionsClient } from '@/features/studio/api/versionsClient';
import type { IWorkflowRunControlClient } from '@/features/studio/api/runsClient';
import { makeRun } from '@/shared/test/runFixtures';

/** Shows the current URL so tests can assert the filters are held in it. */
function LocationProbe() {
  const location = useLocation();
  return <output data-testid="url">{`${location.pathname}${location.search}`}</output>;
}

interface Setup {
  listRuns?: IWorkflowRunReadClient['listRuns'];
  initialUrl?: string;
  projectId?: string | null;
  control?: Partial<IWorkflowRunControlClient>;
  workflows?: Array<{ workflowId: string; name: string }>;
  promoted?: number | null;
  /** Permission codes held; defaults to the run-view permission and the run-start permission. */
  permissions?: readonly string[] | PermissionState;
}

/** Renders the list page with faked clients. */
function renderPage({ listRuns, initialUrl = '/runs', projectId = null, control = {}, workflows = [{ workflowId: 'wf-1', name: 'Claims intake' }], promoted = 3, permissions = [PERMISSIONS.runsView, PERMISSIONS.runsStart] }: Setup = {}) {
  const read: IWorkflowRunReadClient = {
    listRuns: listRuns ?? vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null })),
    getRunDetail: vi.fn(),
  };
  const projectClient = {
    listProjects: vi.fn(async () => [{ projectId: 'p-1', name: 'Claims', description: null, statusCode: 'Active', createdAtUtc: '' }]),
  } as unknown as IProjectClient;
  const workflowDefinitionClient = {
    listWorkflows: vi.fn(async () => workflows.map((w) => ({ ...w, description: null, projectId: null, createdAtUtc: '' }))),
  } as unknown as IWorkflowDefinitionClient;
  const versionsClient = {
    getPromotionOverview: vi.fn(async () => ({
      environments: [{ environment: 'Dev', versionId: promoted === null ? null : 'v', versionNumber: promoted }],
      history: [],
    })),
  } as unknown as IVersionsClient;
  const runControlClient: IWorkflowRunControlClient = {
    startRun: vi.fn(async () => ({ runId: 'new-run' })),
    cancelRun: vi.fn(),
    rerun: vi.fn(),
    ...control,
  };
  render(
    <AuthContextTestHarness session={null} permissions={permissions}>
    <ClientProvider clients={{ workflowRunReadClient: read, projectClient, workflowDefinitionClient, versionsClient, runControlClient }}>
      <MemoryRouter initialEntries={[initialUrl]}>
        <Routes>
          <Route
            path="*"
            element={
              <>
                <RunListPage projectId={projectId} />
                <LocationProbe />
              </>
            }
          />
        </Routes>
      </MemoryRouter>
    </ClientProvider>
    </AuthContextTestHarness>,
  );
  return { read, runControlClient };
}

describe('RunListPage states', () => {
  it('shows loading, then the runs', async () => {
    renderPage();
    expect(screen.getByText('Loading runs…')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'Claims intake' })).toBeInTheDocument();
  });

  it('shows an empty state with a way forward when there are no runs at all', async () => {
    renderPage({ listRuns: vi.fn(async () => ({ items: [], nextCursor: null })) });
    expect(await screen.findByText(/No runs yet/)).toBeInTheDocument();
  });

  it('shows a filtered-empty state with a Clear filters action', async () => {
    renderPage({ listRuns: vi.fn(async () => ({ items: [], nextCursor: null })), initialUrl: '/runs?status=Failed' });
    expect(await screen.findByText(/No runs match these filters/)).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Clear filters' })[0]);
    await waitFor(() => expect(screen.getByTestId('url')).toHaveTextContent('/runs'));
    expect(screen.getByTestId('url').textContent).not.toMatch(/status/);
  });

  it('shows the server message on an error', async () => {
    renderPage({ listRuns: vi.fn(async () => { throw new ApiError('Gateway exploded', 500, 'unknown'); }) });
    expect(await screen.findByRole('alert')).toHaveTextContent('Gateway exploded');
  });

  it('says the person may not view runs on a 403', async () => {
    renderPage({ listRuns: vi.fn(async () => { throw new ApiError('Forbidden', 403, 'forbidden'); }) });
    expect(await screen.findByRole('alert')).toHaveTextContent(/do not have permission to view runs/i);
  });
});

describe('RunListPage filters and paging', () => {
  it('reads filters from the URL and sends them to the server; "All projects" is explicit', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns, initialUrl: '/runs?status=Failed&workflowId=wf-1' });
    await screen.findByRole('link', { name: 'Claims intake' });
    expect(listRuns).toHaveBeenCalledWith(null, 50, expect.objectContaining({ status: 'Failed', workflowId: 'wf-1', projectId: null }));
    expect(screen.getByLabelText('Project')).toHaveDisplayValue('All projects');
    expect(screen.getByLabelText('Status')).toHaveDisplayValue('Failed');
  });

  it('changing a filter writes it to the URL and asks the server again from page one', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns });
    await screen.findByRole('link', { name: 'Claims intake' });
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Paused' } });
    await waitFor(() => expect(screen.getByTestId('url')).toHaveTextContent('status=Paused'));
    await waitFor(() => expect(listRuns).toHaveBeenLastCalledWith(null, 50, expect.objectContaining({ status: 'Paused' })));
  });

  it('Started by filter: Anyone omits the kind, People sends Person, and the choice is held in the URL', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns });
    await screen.findByRole('link', { name: 'Claims intake' });
    expect(screen.getByLabelText('Started by')).toHaveDisplayValue('Anyone');
    expect(listRuns).toHaveBeenLastCalledWith(null, 50, expect.objectContaining({ startedByKind: null }));
    fireEvent.change(screen.getByLabelText('Started by'), { target: { value: 'Person' } });
    await waitFor(() => expect(screen.getByTestId('url')).toHaveTextContent('startedByKind=Person'));
    await waitFor(() => expect(listRuns).toHaveBeenLastCalledWith(null, 50, expect.objectContaining({ startedByKind: 'Person' })));
    expect(screen.getByLabelText('Started by')).toHaveDisplayValue('People');
    fireEvent.change(screen.getByLabelText('Started by'), { target: { value: '' } });
    await waitFor(() => expect(screen.getByTestId('url').textContent).not.toContain('startedByKind'));
  });

  it('reads the Started by filter from the URL', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns, initialUrl: '/runs?startedByKind=Webhook' });
    await screen.findByRole('link', { name: 'Claims intake' });
    expect(listRuns).toHaveBeenCalledWith(null, 50, expect.objectContaining({ startedByKind: 'Webhook' }));
    expect(screen.getByLabelText('Started by')).toHaveDisplayValue('Webhook');
  });

  it('picking a project sends that project to the server (no client-side merge)', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns });
    await screen.findByRole('link', { name: 'Claims intake' });
    await screen.findByRole('option', { name: 'Claims' });
    fireEvent.change(screen.getByLabelText('Project'), { target: { value: 'p-1' } });
    await waitFor(() => expect(listRuns).toHaveBeenLastCalledWith(null, 50, expect.objectContaining({ projectId: 'p-1' })));
  });

  it('a project tab fixes the project, hides the Project filter, and keeps the tab parameter', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns, projectId: 'p-9', initialUrl: '/projects/p-9?tab=runs' });
    await screen.findByRole('link', { name: 'Claims intake' });
    expect(listRuns).toHaveBeenCalledWith(null, 50, expect.objectContaining({ projectId: 'p-9' }));
    expect(screen.queryByLabelText('Project')).toBeNull();
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Failed' } });
    await waitFor(() => expect(screen.getByTestId('url')).toHaveTextContent('/projects/p-9?tab=runs&status=Failed'));
  });

  it('does not ask the server when the date range is back to front', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [], nextCursor: null }));
    renderPage({ listRuns, initialUrl: '/runs?from=2026-02-01&to=2026-01-01' });
    expect(await screen.findByRole('alert')).toHaveTextContent(/after/i);
    expect(listRuns).not.toHaveBeenCalled();
  });

  it('shows the shared pager and asks for the next page with the offset cursor', async () => {
    const listRuns = vi
      .fn<IWorkflowRunReadClient['listRuns']>()
      .mockResolvedValueOnce({ items: [makeRun({ runId: 'r-1', workflowName: 'First flow' })], nextCursor: '50' })
      .mockResolvedValueOnce({ items: [makeRun({ runId: 'r-2', workflowName: 'Second flow' })], nextCursor: null });
    renderPage({ listRuns });
    await screen.findByRole('link', { name: 'First flow' });
    const pager = screen.getByRole('navigation', { name: 'Runs pages' });
    expect(within(pager).getByText(/more available/)).toBeInTheDocument();
    expect(within(pager).getByRole('button', { name: 'Last page' })).toBeDisabled();
    fireEvent.click(within(pager).getByRole('button', { name: 'Next page' }));
    await screen.findByRole('link', { name: 'Second flow' });
    expect(listRuns).toHaveBeenLastCalledWith('50', 50, expect.anything());
    expect(screen.queryByRole('link', { name: 'First flow' })).toBeNull();
    expect(screen.getByTestId('url')).toHaveTextContent('page=2');
    expect(within(screen.getByRole('navigation', { name: 'Runs pages' })).getByRole('button', { name: 'Next page' })).toBeDisabled();
  });

  it('requests the page the URL names, and a new page size starts again from page 1', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns, initialUrl: '/runs?page=3' });
    await waitFor(() => expect(listRuns).toHaveBeenCalledWith('100', 50, expect.anything()));
    fireEvent.change(await screen.findByLabelText('Rows per page'), { target: { value: '25' } });
    await waitFor(() => expect(listRuns).toHaveBeenLastCalledWith(null, 25, expect.anything()));
    expect(screen.getByTestId('url').textContent).not.toContain('page=3');
  });

  it('returns to page 1 when a filter changes', async () => {
    const listRuns = vi.fn(async (): Promise<RunSummaryPage> => ({ items: [makeRun()], nextCursor: null }));
    renderPage({ listRuns, initialUrl: '/runs?page=2' });
    await waitFor(() => expect(listRuns).toHaveBeenCalledWith('50', 50, expect.anything()));
    fireEvent.change(await screen.findByLabelText('Status'), { target: { value: 'Failed' } });
    await waitFor(() => expect(listRuns).toHaveBeenLastCalledWith(null, 50, expect.objectContaining({ status: 'Failed' })));
    expect(screen.getByTestId('url').textContent).not.toContain('page=');
    expect(screen.getByTestId('url').textContent).toContain('status=Failed');
  });
});

describe('RunListPage Start run permission', () => {
  it.each([
    ['without the run-start permission', [PERMISSIONS.runsView]],
    ['while permissions load', { status: 'loading' } as PermissionState],
    ['after a failed permission lookup', { status: 'failed' } as PermissionState],
  ])('hides the Start run button %s', async (_name, permissions) => {
    renderPage({ permissions });
    await screen.findByRole('link', { name: 'Claims intake' });
    expect(screen.queryByRole('button', { name: /Start run/ })).toBeNull();
  });

  it('offers the Start run button with the run-start permission', async () => {
    renderPage({ permissions: [PERMISSIONS.runsView, PERMISSIONS.runsStart] });
    expect(await screen.findByRole('button', { name: /Start run/ })).toBeInTheDocument();
  });
});

describe('RunListPage Start run', () => {
  /** Opens the dialog and chooses the one workflow. */
  async function openAndChoose() {
    fireEvent.click(await screen.findByRole('button', { name: /Start run/ }));
    const dialog = await screen.findByRole('dialog');
    const select = await within(dialog).findByLabelText('Workflow');
    await within(dialog).findByRole('option', { name: 'Claims intake' });
    fireEvent.change(select, { target: { value: 'wf-1' } });
  }

  it('says which version will run, then starts it', async () => {
    const { runControlClient } = renderPage();
    await openAndChoose();
    expect(await screen.findByTestId('start-run-target')).toHaveTextContent(/version 3/);
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Start run' }));
    await waitFor(() => expect(runControlClient.startRun).toHaveBeenCalledWith('wf-1', expect.stringContaining('{')));
  });

  it('refuses to start, with the reason, when nothing is promoted', async () => {
    const { runControlClient } = renderPage({ promoted: null });
    await openAndChoose();
    expect(await screen.findByTestId('start-run-not-promoted')).toHaveTextContent(/Nothing is promoted/);
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Start run' })).toBeDisabled();
    expect(runControlClient.startRun).not.toHaveBeenCalled();
  });

  it('shows the Gateway refusal, such as a 403', async () => {
    renderPage({ control: { startRun: vi.fn(async () => { throw new ApiError('Forbidden', 403, 'forbidden'); }) } });
    await openAndChoose();
    await screen.findByTestId('start-run-target');
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Start run' }));
    expect(await screen.findByTestId('start-run-error')).toHaveTextContent(/do not have permission to start runs/i);
  });

  it('explains when there are no workflows to run', async () => {
    renderPage({ workflows: [] });
    fireEvent.click(await screen.findByRole('button', { name: /Start run/ }));
    expect(await screen.findByText(/no workflows to run/i)).toBeInTheDocument();
  });
});
