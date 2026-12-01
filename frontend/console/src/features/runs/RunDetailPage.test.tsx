/**
 * File: RunDetailPage.test.tsx
 * Component tests for the Execution console's run detail page. Client INTERFACES are faked (never
 * the network). Covers: loading, not-found, 403 and error states; the paused-on-a-person state
 * (who, which step, SLA); failure reason; the "Cancellation requested" fact; Cancel and Run again
 * shown only where the state machine allows them; the Run again copy that states it uses the
 * currently promoted version before confirming; the breadcrumb's Runs step returning to where the person came from;
 * and (2026-11-20, polish part 2a) the detail-page layout: breadcrumb, status chip, subtitle, actions top right,
 * the Details card of facts, and no floating bar.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { RunDetailPage } from './RunDetailPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { FakeApprovalClient } from '@/shared/test/fakeClients';
import { makeApprovalDetail, makeApprovalTask } from '@/shared/test/approvalFixtures';
import type { IApprovalClient } from '@/shared/api/IApprovalClient';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { RunDetail } from '@/shared/api/types';
import type { PermissionState } from '@/features/auth/AuthContext';
import type { IRunTimelineReadClient, IWorkflowRunControlClient } from '@/features/studio/api/runsClient';
import type { RunTimelineDto } from '@/features/studio/domain/runs/runView';
import { makeRun, makeTimeline } from '@/shared/test/runFixtures';

const RUN_ID = '0f420654-ddab-4ae9-b7af-233099a94048';

interface Setup {
  detail?: RunDetail | ApiError;
  timeline?: RunTimelineDto | ApiError;
  control?: Partial<IWorkflowRunControlClient>;
  initialEntry?: string | { pathname: string; state: unknown };
  /** Permission codes held; defaults to the run-view permission, the run-start permission and the run-cancel permission (no the approval-resolve permission). */
  permissions?: readonly string[] | PermissionState;
  approvalClient?: IApprovalClient;
}

/** Renders the page at /runs/:runId with faked clients; returns the fakes for assertions. */
function renderPage({ detail = makeRun(), timeline = makeTimeline(), control = {}, initialEntry = '/runs/r1', permissions = [PERMISSIONS.runsView, PERMISSIONS.runsStart, PERMISSIONS.runsCancel], approvalClient }: Setup = {}) {
  const read: IWorkflowRunReadClient = {
    listRuns: vi.fn(),
    getRunDetail: vi.fn(async () => {
      if (detail instanceof ApiError) throw detail;
      return detail;
    }),
  };
  const timelineClient: IRunTimelineReadClient = {
    getTimeline: vi.fn(async () => {
      if (timeline instanceof ApiError) throw timeline;
      return timeline;
    }),
  };
  const runControl: IWorkflowRunControlClient = {
    startRun: vi.fn(),
    cancelRun: vi.fn(async () => {}),
    rerun: vi.fn(async () => ({ runId: 'r2' })),
    ...control,
  };
  const session = { userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };
  render(
    <AuthContextTestHarness session={session} permissions={permissions}>
      <ClientProvider
        clients={{ workflowRunReadClient: read, runTimelineClient: timelineClient, runControlClient: runControl, ...(approvalClient ? { approvalClient } : {}) }}
      >
        <MemoryRouter initialEntries={[initialEntry as string]}>
          <Routes>
            <Route path="/runs" element={<p>Runs list</p>} />
            <Route path="/runs/:runId" element={<RunDetailPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return { read, timelineClient, runControl };
}

describe('RunDetailPage states', () => {
  it('shows a loading state first', () => {
    renderPage();
    expect(screen.getByText('Loading run…')).toBeInTheDocument();
  });

  it('shows workflow, version, project, trigger and the input', async () => {
    renderPage();
    expect(await screen.findByRole('heading', { name: /Claims intake/ })).toBeInTheDocument();
    expect(screen.getByText('Claims')).toBeInTheDocument();
    expect(screen.getByText('Manual')).toBeInTheDocument();
    expect(await screen.findByTestId('run-input')).toHaveTextContent('"claim": 48213');
  });

  it('shows one origin row: Started by, Ran on machine (runner) and Run as', async () => {
    renderPage({
      detail: makeRun({
        startedBy: { kind: 'Queue', label: 'Queue Invoices', isRerun: false },
        ranOn: { machineName: 'RUNNER-01', runnerId: 'runner-a', runAs: 'svc-runner' },
      }),
    });
    const row = await screen.findByTestId('run-origin');
    expect(row).toHaveTextContent('Started by Queue Invoices · Ran on RUNNER-01 (runner-a) · Run as svc-runner');
    expect(screen.queryByTestId('run-resumed-on')).toBeNull();
  });

  it('omits Ran on and Run as for an older run without host data', async () => {
    renderPage({ detail: makeRun({ startedBy: { kind: 'Person', label: 'Priya Nair', isRerun: false }, ranOn: null }) });
    const row = await screen.findByTestId('run-origin');
    expect(row).toHaveTextContent(/^Started by Priya Nair$/);
  });

  it('shows the Resumed line only when the run resumed on another runner', async () => {
    renderPage({
      detail: makeRun({
        ranOn: { machineName: 'RUNNER-01', runnerId: 'runner-a', runAs: 'svc-runner' },
        resumedOn: { machineName: 'RUNNER-02', runnerId: 'runner-b', runAs: 'svc-runner', after: 'approval' },
      }),
    });
    expect(await screen.findByTestId('run-resumed-on')).toHaveTextContent('Resumed on RUNNER-02 after approval');
  });

  it('says it resumed after a timer when that is what it waited for', async () => {
    renderPage({ detail: makeRun({ resumedOn: { machineName: 'RUNNER-02', runnerId: 'runner-b', runAs: 'svc', after: 'timer' } }) });
    expect(await screen.findByTestId('run-resumed-on')).toHaveTextContent('Resumed on RUNNER-02 after timer');
  });

  it('says the run was not found on a 404', async () => {
    renderPage({ detail: new ApiError('nope', 404, 'not-found') });
    expect(await screen.findByRole('alert')).toHaveTextContent(/not found/i);
  });

  it('says the person may not view the run on a 403', async () => {
    renderPage({ detail: new ApiError('Forbidden', 403, 'forbidden') });
    expect(await screen.findByRole('alert')).toHaveTextContent(/do not have permission to view this run/i);
  });

  it('shows the server message for any other error', async () => {
    renderPage({ detail: new ApiError('Something broke', 500, 'unknown') });
    expect(await screen.findByRole('alert')).toHaveTextContent('Something broke');
  });

  it('explains a timeline the person may not read', async () => {
    renderPage({ timeline: new ApiError('Forbidden', 403, 'forbidden') });
    expect(await screen.findByText(/permission to view this run.s timeline/i)).toBeInTheDocument();
  });

  it('explains a queued run the Runner has not picked up', async () => {
    renderPage({ timeline: makeTimeline({ status: 'Queued', historyAvailable: false }) });
    expect(await screen.findByTestId('run-no-history')).toBeInTheDocument();
  });
});

describe('RunDetailPage timeline', () => {
  it('shows node steps from the shared timeline', async () => {
    renderPage({
      timeline: makeTimeline({
        nodes: [{ nodeId: 'fetch', nodeType: 'toolkit.http', visit: 1, state: 'Succeeded', startedAt: new Date(Date.now() - 3000).toISOString(), completedAt: new Date().toISOString(), summary: 'HTTP 200', errorCategory: null, errorMessage: null }],
      }),
    });
    expect(await screen.findByTestId('run-step-fetch')).toHaveTextContent('Succeeded');
  });

  it('shows who a paused run waits on, at which step, with the SLA deadline, from the timeline when the viewer cannot read the task', async () => {
    renderPage({
      detail: makeRun({ status: 'Paused' }),
      timeline: makeTimeline({
        status: 'Paused',
        approval: { approvalTaskId: 't1', nodeId: 'Gate', assigneeRule: 'role:Approver', createdAt: new Date().toISOString(), slaDeadline: new Date(Date.now() + 2 * 3_600_000).toISOString(), slaBreached: false },
      }),
      permissions: [PERMISSIONS.runsView],
    });
    const banner = await screen.findByTestId('run-waiting-approval');
    expect(banner).toHaveTextContent('role Approver');
    expect(banner).toHaveTextContent('Gate');
    expect(banner).toHaveTextContent(/SLA due in/);
    expect(screen.queryByText(/Open the approvals inbox/)).toBeNull();
    expect(screen.queryByText(/stuck/i)).toBeNull();
  });

  it('never shows a raw user id as the assignee when the task cannot be read', async () => {
    renderPage({
      detail: makeRun({ status: 'Paused' }),
      timeline: makeTimeline({
        status: 'Paused',
        approval: { approvalTaskId: 't1', nodeId: 'Gate', assigneeRule: 'user:6f1c3a52-0000-0000-0000-000000000001', createdAt: new Date().toISOString(), slaDeadline: new Date(Date.now() + 3_600_000).toISOString(), slaBreached: false },
      }),
    });
    const banner = await screen.findByTestId('run-waiting-approval');
    expect(banner).not.toHaveTextContent('6f1c3a52');
  });

  it('shows the real assignee and step name, and the inbox link, to a viewer who may read the task', async () => {
    const task = makeApprovalTask({ taskId: 't1', assigneeKind: 'user', assignee: 'Jordan Lee', nodeName: 'Manager sign-off' });
    renderPage({
      detail: makeRun({ status: 'Paused' }),
      timeline: makeTimeline({
        status: 'Paused',
        approval: { approvalTaskId: 't1', nodeId: 'Gate', assigneeRule: 'user:6f1c3a52-0000-0000-0000-000000000001', createdAt: new Date().toISOString(), slaDeadline: new Date(Date.now() + 3_600_000).toISOString(), slaBreached: false },
      }),
      permissions: [PERMISSIONS.runsView, PERMISSIONS.approvalsResolve],
      approvalClient: new FakeApprovalClient([task], undefined, { details: { t1: makeApprovalDetail(task) } }),
    });
    const banner = await screen.findByTestId('run-waiting-approval');
    await waitFor(() => expect(banner).toHaveTextContent('Jordan Lee'));
    expect(banner).toHaveTextContent('Manager sign-off');
    expect(banner).not.toHaveTextContent('6f1c3a52');
    expect(screen.getByRole('link', { name: 'Open the approvals inbox' })).toHaveAttribute('href', '/approvals');
  });

  it('shows one line naming the failed step and its reason on a Failed run', async () => {
    renderPage({
      detail: makeRun({ status: 'Failed', completedAt: new Date(), failedStepId: 'n2', failedStepName: 'Read table', failureReason: 'The file has no header row' }),
      timeline: makeTimeline({ status: 'Failed', isTerminal: true, outcome: 'Failed', outcomeSummary: 'x', completedAt: new Date().toISOString(), failedStepId: 'n2', failedStepName: 'Read table', failureReason: 'The file has no header row' }),
    });
    const line = await screen.findByTestId('run-failed-step');
    expect(line).toHaveTextContent('Failed at Read table: The file has no header row');
    expect(screen.queryByTestId('run-failure-reason')).toBeNull();
  });

  it('shows no failed-step line on a run that is not Failed', async () => {
    renderPage({ detail: makeRun({ status: 'Running' }), timeline: makeTimeline({ failedStepName: 'Read table', failureReason: 'stale' }) });
    expect(await screen.findByRole('heading', { name: /Claims intake/ })).toBeInTheDocument();
    expect(screen.queryByTestId('run-failed-step')).toBeNull();
  });

  it('shows the failure reason of a failed run', async () => {
    renderPage({
      detail: makeRun({ status: 'Failed', completedAt: new Date() }),
      timeline: makeTimeline({ status: 'Failed', isTerminal: true, outcome: 'Failed', outcomeSummary: 'HTTP 503 from upstream', completedAt: new Date().toISOString() }),
    });
    expect(await screen.findByTestId('run-failure-reason')).toHaveTextContent(/This run failed\. HTTP 503 from upstream/);
  });

  it('shows a run that Completed on a Failed end step as a business exception, not as failed', async () => {
    renderPage({
      detail: makeRun({ status: 'Completed', completedAt: new Date() }),
      timeline: makeTimeline({ status: 'Completed', isTerminal: true, outcome: 'Failed', outcomeSummary: 'Invoice total does not match the purchase order', completedAt: new Date().toISOString() }),
    });
    const line = await screen.findByTestId('run-business-exception');
    expect(line).toHaveTextContent('Business exception');
    expect(line).toHaveTextContent('Invoice total does not match the purchase order');
    expect(screen.queryByTestId('run-failure-reason')).toBeNull();
    expect(screen.queryByTestId('run-failed-step')).toBeNull();
  });

  it('shows the output once the run is final', async () => {
    renderPage({
      detail: makeRun({ status: 'Completed', completedAt: new Date(), outputPayloadJson: '{"ok":true}' }),
      timeline: makeTimeline({ status: 'Completed', isTerminal: true, outcome: 'Succeeded', completedAt: new Date().toISOString() }),
    });
    expect(await screen.findByTestId('run-output')).toHaveTextContent('"ok": true');
  });
});

describe('RunDetailPage withheld input', () => {
  it('says the input was withheld instead of omitting the block', async () => {
    renderPage({
      detail: makeRun({ status: 'Completed', completedAt: new Date(), inputPayloadJson: null, inputWithheld: true }),
      timeline: makeTimeline({ status: 'Completed', isTerminal: true, outcome: 'Succeeded', inputPayloadJson: null, completedAt: new Date().toISOString() }),
    });
    expect(await screen.findByTestId('run-input-withheld')).toHaveTextContent('Run input withheld: it could not be shown safely.');
    expect(screen.queryByTestId('run-input')).not.toBeInTheDocument();
  });
});

describe('RunDetailPage withheld output', () => {
  it('says the output was withheld instead of omitting the block', async () => {
    renderPage({
      detail: makeRun({ status: 'Completed', completedAt: new Date(), outputPayloadJson: null, outputWithheld: true }),
      timeline: makeTimeline({ status: 'Completed', isTerminal: true, outcome: 'Succeeded', completedAt: new Date().toISOString() }),
    });
    expect(await screen.findByTestId('run-output-withheld')).toHaveTextContent('Run output withheld: it could not be shown safely.');
    expect(screen.queryByTestId('run-output')).not.toBeInTheDocument();
  });
});

describe('RunDetailPage Cancel', () => {
  it('offers Cancel on a live run, confirms, then asks the Gateway with the reason', async () => {
    const { runControl } = renderPage();
    fireEvent.click(await screen.findByTestId('run-cancel'));
    fireEvent.change(screen.getByLabelText(/Reason/), { target: { value: 'wrong input' } });
    fireEvent.click(screen.getByTestId('confirm-cancel'));
    await waitFor(() => expect(runControl.cancelRun).toHaveBeenCalledWith(RUN_ID, 'wrong input'));
  });

  it('styles the cancel-run confirm as the danger button', async () => {
    renderPage();
    fireEvent.click(await screen.findByTestId('run-cancel'));
    expect(screen.getByTestId('confirm-cancel')).toHaveClass('btn-danger');
  });

  it('shows "Cancellation requested" as a fact, keeps the real status, and hides Cancel', async () => {
    renderPage({ timeline: makeTimeline({ cancellationRequested: true }) });
    expect(await screen.findByTestId('cancellation-requested')).toHaveTextContent('Cancellation requested');
    expect(screen.getByText('Running')).toBeInTheDocument();
    expect(screen.queryByTestId('run-cancel')).toBeNull();
    expect(screen.queryByText(/cancelling/i)).toBeNull();
  });

  it('does not offer Cancel on a run that has ended', async () => {
    renderPage({
      detail: makeRun({ status: 'Completed', completedAt: new Date() }),
      timeline: makeTimeline({ status: 'Completed', isTerminal: true, outcome: 'Succeeded' }),
    });
    await screen.findByRole('heading', { name: /Claims intake/ });
    expect(screen.queryByTestId('run-cancel')).toBeNull();
  });

  it.each([
    ['without the run-cancel permission', [PERMISSIONS.runsView, PERMISSIONS.runsStart]],
    ['while permissions load', { status: 'loading' } as PermissionState],
    ['after a failed permission lookup', { status: 'failed' } as PermissionState],
  ])('hides Cancel on a live run %s', async (_name, permissions) => {
    renderPage({ permissions });
    await screen.findByRole('heading', { name: /Claims intake/ });
    expect(screen.queryByTestId('run-cancel')).toBeNull();
  });

  it('says so plainly when the person may not cancel (403)', async () => {
    renderPage({
      control: {
        cancelRun: vi.fn(async () => {
          throw new ApiError('Forbidden', 403, 'forbidden');
        }),
      },
    });
    fireEvent.click(await screen.findByTestId('run-cancel'));
    fireEvent.click(screen.getByTestId('confirm-cancel'));
    expect(await screen.findByTestId('action-error')).toHaveTextContent(/do not have permission to cancel/i);
  });
});

describe('RunDetailPage Run again', () => {
  const finished = {
    detail: makeRun({ status: 'Failed', completedAt: new Date() }),
    timeline: makeTimeline({ status: 'Failed', isTerminal: true, outcome: 'Failed', outcomeSummary: 'boom' }),
  };

  it.each([
    ['without the run-start permission', [PERMISSIONS.runsView, PERMISSIONS.runsCancel]],
    ['while permissions load', { status: 'loading' } as PermissionState],
    ['after a failed permission lookup', { status: 'failed' } as PermissionState],
  ])('is not offered on a finished run %s', async (_name, permissions) => {
    renderPage({ ...finished, permissions });
    await screen.findByRole('heading', { name: /Claims intake/ });
    expect(screen.queryByTestId('run-again')).toBeNull();
  });

  it('is not offered while the run is live', async () => {
    renderPage();
    await screen.findByRole('heading', { name: /Claims intake/ });
    expect(screen.queryByTestId('run-again')).toBeNull();
  });

  it('states it uses the currently promoted version, and which version this run used, before confirming', async () => {
    const { runControl } = renderPage(finished);
    fireEvent.click(await screen.findByTestId('run-again'));
    const copy = screen.getByTestId('rerun-copy');
    expect(copy).toHaveTextContent(/currently promoted to Dev/);
    expect(copy).toHaveTextContent(/this run used v3/);
    // Nothing has been started yet: confirmation comes first.
    expect(runControl.rerun).not.toHaveBeenCalled();
  });

  it('starts the new run only on confirm', async () => {
    const { runControl } = renderPage(finished);
    fireEvent.click(await screen.findByTestId('run-again'));
    fireEvent.click(screen.getByTestId('confirm-rerun'));
    await waitFor(() => expect(runControl.rerun).toHaveBeenCalledWith(RUN_ID));
  });

  it('shows the Gateway reason when nothing is promoted (409)', async () => {
    renderPage({
      ...finished,
      control: {
        rerun: vi.fn(async () => {
          throw new ApiError('Nothing is promoted to Dev.', 409, 'already-resolved');
        }),
      },
    });
    fireEvent.click(await screen.findByTestId('run-again'));
    fireEvent.click(screen.getByTestId('confirm-rerun'));
    expect(await screen.findByTestId('action-error')).toHaveTextContent('Nothing is promoted to Dev.');
  });

  it('is not offered when the workflow was deleted', async () => {
    renderPage({ ...finished, detail: makeRun({ status: 'Failed', completedAt: new Date(), workflowDeleted: true, workflowName: null }) });
    await screen.findByRole('heading', { name: /Deleted workflow/ });
    expect(screen.queryByTestId('run-again')).toBeNull();
  });
});

describe('RunDetailPage Back', () => {
  it('returns to the list the person came from, with its project tab and filters', async () => {
    renderPage({ initialEntry: { pathname: '/runs/r1', state: { from: '/projects/p-1?tab=runs&status=Failed' } } });
    const back = within(await screen.findByRole('navigation', { name: 'Breadcrumb' })).getByRole('link', { name: 'Runs' });
    expect(back).toHaveAttribute('href', '/projects/p-1?tab=runs&status=Failed');
  });

  it('falls back to the Runs list when opened directly', async () => {
    renderPage();
    expect(within(await screen.findByRole('navigation', { name: 'Breadcrumb' })).getByRole('link', { name: 'Runs' })).toHaveAttribute('href', '/runs');
  });
});

describe('RunDetailPage detail layout', () => {
  it('has a breadcrumb "Runs / workflow name" with the current page marked', async () => {
    renderPage();
    const nav = await screen.findByRole('navigation', { name: 'Breadcrumb' });
    expect(within(nav).getByRole('link', { name: 'Runs' })).toHaveAttribute('href', '/runs');
    expect(within(nav).getByText('Claims intake')).toHaveAttribute('aria-current', 'page');
  });

  it('shows the status as a chip from the run status mapping, with a subtitle of project and trigger', async () => {
    renderPage();
    const chip = await screen.findByTestId('status-chip');
    expect(chip).toHaveAttribute('data-tone');
    const header = chip.closest('header')!;
    expect(header.textContent).toContain('Claims');
    expect(header.textContent).toContain('Manual');
  });

  it('keeps the actions in the header group and the tone of a failed run as danger', async () => {
    renderPage({ ...{ detail: makeRun({ status: 'Failed', completedAt: new Date() }), timeline: makeTimeline({ status: 'Failed', isTerminal: true }) } });
    const group = await screen.findByRole('group', { name: 'Run actions' });
    expect(within(group).getByTestId('run-step-details')).toBeTruthy();
    expect(screen.getByTestId('status-chip')).toHaveAttribute('data-tone', 'danger');
    expect(screen.getByTestId('status-chip')).toHaveTextContent('Failed');
  });

  it('shows the Details card with the run id, version, project, trigger and times', async () => {
    renderPage();
    const card = await screen.findByRole('complementary', { name: 'Details' });
    expect(within(card).getByText(RUN_ID)).toBeTruthy();
    for (const label of ['Run ID', 'Workflow version', 'Project', 'Trigger', 'Started', 'Completed']) expect(within(card).getByText(label)).toBeTruthy();
    expect(within(card).getByText('Manual')).toBeTruthy();
  });

  it('has no floating action bar', async () => {
    renderPage();
    await screen.findByRole('complementary', { name: 'Details' });
    expect(document.querySelector('.sticky')).toBeNull();
  });
});
