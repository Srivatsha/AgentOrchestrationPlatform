/**
 * File: DashboardPage.test.tsx
 * The Dashboard (mockup layout) with faked clients: the key figures come from the summary (Failed runs (24 h) always, Queue backlog only while items wait), a figure the
 * summary does not serve is absent (no Services card, no extra tiles), the cards (Recent runs, Waiting for you,
 * Needs attention) show the lists, the period and project pickers reach the data calls, Start run follows the
 * run-start permission, and a 404 for the selected project shows as an alert.
 */
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { DashboardPage, formatProcessingTime } from './DashboardPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { DashboardSummary, IDashboardClient } from '@/shared/api/IDashboardClient';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { IApprovalClient } from '@/shared/api/IApprovalClient';
import type { ApprovalTask, RunSummary } from '@/shared/api/types';

/** Builds a summary with the given queue overrides. */
function makeSummary(queues: Partial<DashboardSummary['queues']> = {}): DashboardSummary {
  return {
    runs: { queued: 1, running: 2, paused: 3, completed: 4, failed: 5, cancelled: 0, successRatePercent: 44 },
    approvals: { pendingCount: 3, breachedCount: 1, medianResolutionMinutes: 12 },
    queues: { newCount: 17, inProgressCount: 2, successfulCount: 3, failedCount: 4, abandonedCount: 7, averageProcessingSeconds: 200, ...queues },
    cost: { totalCostUsd: 42.1, totalPromptTokens: 1, totalCompletionTokens: 1, callCount: 9 },
    agentActivity: { activeSessionCount: 6, totalSessionCountInWindow: 10 },
  };
}

/** A run row for the lists. */
function makeRun(runId: string, status: RunSummary['status'], name: string): RunSummary {
  return {
    runId, status, workflowVersionId: 'v', startedAt: new Date('2026-11-24T10:00:00Z'), completedAt: new Date('2026-11-24T10:00:15Z'), outputPayloadJson: null,
    workflowId: 'wf', workflowName: name, workflowVersionNumber: 8, projectId: 'p-1', projectName: 'Support', trigger: 'Manual', rerunOfRunId: null,
    cancellationRequested: false, cancellationRequestedAt: null, inputPayloadJson: null, workflowDeleted: false, outputWithheld: false,
  } as RunSummary;
}

const task = {
  taskId: 't1', runId: 'r9', nodeId: 'n', nodeName: 'Approve payment over limit', assigneeKind: 'role', assignee: 'AP', status: 'Pending',
  createdAt: new Date(), slaDueAt: new Date('2026-11-25T10:00:00Z'), slaBreached: false, workflowId: 'wf', workflowName: 'Invoice Exceptions', workflowVersionNumber: 3,
} as unknown as ApprovalTask;

/** Renders the page with faked clients, an optional `?projectId=` and the given permissions. */
function renderPage(opts: { getSummary?: IDashboardClient['getSummary']; listRuns?: IWorkflowRunReadClient['listRuns']; projectId?: string | null; permissions?: string[] } = {}) {
  const getSummary = opts.getSummary ?? vi.fn(async () => makeSummary());
  const listRuns =
    opts.listRuns ??
    vi.fn(async (_c: string | null, _n: number, filter?: { status?: string | null }) => ({
      items: filter?.status === 'Failed' ? [makeRun('rf', 'Failed', 'Vendor Sync')] : [makeRun('r1', 'Completed', 'Invoice Processing')],
      nextCursor: null,
    }));
  const approvalClient = { listPendingTasksPage: vi.fn(async () => ({ items: [task], totalCount: 1 })) } as unknown as IApprovalClient;
  const dashboardClient = { getSummary } as unknown as IDashboardClient;
  const workflowRunReadClient = { listRuns, getRunDetail: vi.fn() } as unknown as IWorkflowRunReadClient;
  render(
    <AuthContextTestHarness session={null} permissions={opts.permissions ?? [PERMISSIONS.runsView, PERMISSIONS.runsStart]}>
      <MemoryRouter initialEntries={[opts.projectId ? `/dashboard?projectId=${opts.projectId}` : '/dashboard']}>
        <ClientProvider clients={{ dashboardClient, workflowRunReadClient, approvalClient }}>
          <DashboardPage />
        </ClientProvider>
      </MemoryRouter>
    </AuthContextTestHarness>,
  );
  return { getSummary, listRuns };
}

describe('DashboardPage', () => {
  it('shows the key figures from the summary, with Failed runs (24 h) in place of an always-on Queue backlog', async () => {
    renderPage();
    await screen.findAllByTestId('kpi-tile');
    const tiles = screen.getAllByTestId('kpi-tile');
    const labels = tiles.map((t) => t.querySelector('span')?.textContent);
    expect(labels).toEqual(['Runs', 'Success rate', 'Waiting for you', 'Failed runs (24 h)', 'Queue backlog', 'LLM cost']);
    expect(within(tiles[0]).getByText('15')).toBeTruthy();
    expect(within(tiles[1]).getByText('44%')).toBeTruthy();
    expect(within(tiles[2]).getByText('3')).toBeTruthy();
    expect(within(tiles[4]).getByText('17')).toBeTruthy();
    expect(within(tiles[5]).getByText('$42.10')).toBeTruthy();
  });

  it('counts failed runs from a one-day summary and links to Runs filtered to Failed since yesterday', async () => {
    const { getSummary } = renderPage({ projectId: 'p-1' });
    const link = await screen.findByRole('link', { name: /Failed runs in the last 24 hours: 5/ });
    expect(getSummary).toHaveBeenCalledWith(1, 'p-1');
    const href = link.getAttribute('href') ?? '';
    expect(href).toMatch(/^\/runs\?status=Failed&from=\d{4}-\d{2}-\d{2}&projectId=p-1$/);
  });

  it('hides Queue backlog when no queue item is waiting', async () => {
    renderPage({ getSummary: vi.fn(async () => makeSummary({ newCount: 0 })) });
    await screen.findByRole('link', { name: /Failed runs in the last 24 hours/ });
    expect(screen.queryByText('Queue backlog')).toBeNull();
    expect(screen.getAllByTestId('kpi-tile')).toHaveLength(5);
  });

  it('has no Services card and no tile the summary does not serve', async () => {
    renderPage();
    await screen.findAllByTestId('kpi-tile');
    expect(screen.queryByRole('region', { name: 'Services' })).toBeNull();
    expect(screen.queryByText(/recorded sessions/i)).toBeNull();
  });

  it('shows the Recent runs, Waiting for you and Needs attention cards from their lists', async () => {
    renderPage();
    const recent = await screen.findByRole('region', { name: 'Recent runs' });
    expect(await within(recent).findByRole('link', { name: 'Invoice Processing' })).toBeTruthy();
    const waiting = screen.getByRole('region', { name: 'Waiting for you' });
    expect(await within(waiting).findByText('Approve payment over limit')).toBeTruthy();
    const attention = screen.getByRole('region', { name: 'Needs attention' });
    expect(await within(attention).findByText('Vendor Sync v8 failed')).toBeTruthy();
    expect(within(attention).getByText(/1 approval past the SLA deadline/)).toBeTruthy();
    expect(within(attention).getByText(/4 failed and 7 abandoned queue items/)).toBeTruthy();
  });

  it('sends the period to the summary and as a start-time filter to the run lists', async () => {
    const { getSummary, listRuns } = renderPage();
    await screen.findAllByTestId('kpi-tile');
    expect(getSummary).toHaveBeenCalledWith(7, null);
    fireEvent.change(screen.getByRole('combobox', { name: 'Period' }), { target: { value: '30' } });
    await waitFor(() => expect(getSummary).toHaveBeenCalledWith(30, null));
    await waitFor(() => expect((listRuns as ReturnType<typeof vi.fn>).mock.calls.some((c) => c[2]?.from && c[2]?.projectId === null)).toBe(true));
  });

  it('passes the selected project to the summary and the run lists, and marks tenant-wide figures', async () => {
    const { getSummary, listRuns } = renderPage({ projectId: 'p-1' });
    await screen.findAllByTestId('kpi-tile');
    expect(getSummary).toHaveBeenCalledWith(7, 'p-1');
    await waitFor(() => expect((listRuns as ReturnType<typeof vi.fn>).mock.calls[0][2].projectId).toBe('p-1'));
    expect(screen.getAllByText(/all projects/).length).toBeGreaterThan(0);
  });

  it('offers Start run with the run-start permission and opens the dialog', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: /Start run/ }));
    expect(await screen.findByRole('dialog')).toBeTruthy();
  });

  it('hides Start run without the run-start permission', async () => {
    renderPage({ permissions: [PERMISSIONS.runsView] });
    await screen.findAllByTestId('kpi-tile');
    expect(screen.queryByRole('button', { name: /Start run/ })).toBeNull();
  });

  it('says so when a list could not load, without breaking the page', async () => {
    renderPage({ listRuns: vi.fn(async () => { throw new ApiError('no', 403, 'forbidden'); }) });
    const recent = await screen.findByRole('region', { name: 'Recent runs' });
    expect(await within(recent).findByText('Could not load this list.')).toBeTruthy();
    expect(await screen.findAllByTestId('kpi-tile')).toHaveLength(6);
  });

  it('shows a 404 for the selected project as an alert', async () => {
    renderPage({ getSummary: vi.fn(async () => { throw new ApiError('Project not found.', 404, 'not-found'); }), projectId: 'gone' });
    await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('Project not found.'));
  });
});

describe('formatProcessingTime', () => {
  it('formats seconds, minutes, hours and null', () => {
    expect(formatProcessingTime(45)).toBe('45s');
    expect(formatProcessingTime(200)).toBe('3m 20s');
    expect(formatProcessingTime(3900)).toBe('1h 5m');
    expect(formatProcessingTime(null)).toBe('—');
  });
});
