/**
 * File: ApprovalInboxPage.test.tsx
 * Component tests for the approval inbox. The client INTERFACE is faked (never the network; the real
 * HTTP client is covered in `src/shared/api/HttpApprovalClient.test.ts`). Covers: loading, empty, error and
 * 403 states for both views; the real assignee, workflow and version, and run link; the decision
 * dialog's run input, preceding output and truncated notice; approve and reject (comment required);
 * and the already-handled, 403 and 404 outcomes of a resolve; the resolved view's decision, resolver,
 * comment and time; the Submit button style per decision and the exact `?view=` URL writes of the tabs.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { ApprovalInboxPage } from './ApprovalInboxPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { ApiError } from '@/shared/api/errors';
import { FakeApprovalClient, FakeProjectClient, type FakeApprovalOptions } from '@/shared/test/fakeClients';
import { makeApprovalDetail, makeApprovalTask } from '@/shared/test/approvalFixtures';
import type { IApprovalClient } from '@/shared/api/IApprovalClient';
import type { ApprovalTask } from '@/shared/api/types';

const SESSION = {
  userId: 'u-1',
  tenantId: 't-1',
  expiresAtUtc: new Date('2099-01-01T00:00:00Z'),
};

/** Renders the inbox at the given URL with the given client. */
function renderInbox(client: IApprovalClient, entry = '/approvals', permissions: readonly string[] = [PERMISSIONS.approvalsResolve]) {
  return render(
    <AuthContextTestHarness session={SESSION} permissions={permissions}>
      <ClientProvider clients={{ approvalClient: client, projectClient: new FakeProjectClient() }}>
        <MemoryRouter initialEntries={[entry]}>
          <ApprovalInboxPage />
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

/** A fake client with one pending task and optional scripted behaviour. */
function fakeWith(tasks: ApprovalTask[], resolveBehavior?: (taskId: string, callIndex: number) => void | Promise<never>, options?: FakeApprovalOptions) {
  return new FakeApprovalClient(tasks, resolveBehavior, options);
}

describe('ApprovalInboxPage pending view', () => {
  it('shows a loading state while the list is read', () => {
    const never: IApprovalClient = {
      listPendingTasks: () => new Promise(() => {}),
      listPendingTasksPage: () => new Promise(() => {}),
      listResolvedTasks: async () => [],
      listResolvedTasksPage: async () => ({ items: [], totalCount: 0 }),
      getTask: async () => makeApprovalDetail(),
      resolve: async () => {},
      getCounts: async () => ({ inbox: 0, team: 0, links: 0, total: 0 }),
      getSummary: async () => ({ inbox: 0, team: 0, links: 0, total: 0, overdue: 0, dueSoon: 0, completedCount: 0, averageDecisionSeconds: null }),
    };
    renderInbox(never);
    expect(screen.getByText('Loading approvals…')).toBeInTheDocument();
  });

  it('shows the empty state', async () => {
    renderInbox(fakeWith([]));
    expect(await screen.findByText('Your inbox is empty. Nothing is waiting for you.')).toBeInTheDocument();
  });

  it('shows the real assignee, workflow with version, step, SLA and a link to the run', async () => {
    const task = makeApprovalTask({ assignee: 'Jordan Lee', assigneeKind: 'user' });
    renderInbox(fakeWith([task]));
    const row = await screen.findByTestId(`approval-row-${task.taskId}`);
    expect(row).toHaveTextContent('Manager sign-off');
    expect(row).toHaveTextContent('Claims intake v3');
    expect(row).toHaveTextContent('Jordan Lee');
    expect(row).toHaveTextContent(/due in/);
    expect(within(row).getByRole('link')).toHaveAttribute('href', `/runs/${task.runId}`);
  });

  it('names a role assignee as a role and calls out an overdue SLA', async () => {
    const task = makeApprovalTask({ slaDueAt: new Date(Date.now() - 30 * 60_000), slaBreached: true });
    renderInbox(fakeWith([task]));
    const row = await screen.findByTestId(`approval-row-${task.taskId}`);
    expect(row).toHaveTextContent('role Approver');
    expect(row).toHaveTextContent(/overdue by 30m/);
  });

  it('shows a list error honestly', async () => {
    renderInbox(fakeWith([], undefined, { pendingError: new ApiError('Approvals service is unavailable.', 503, 'service-unavailable') }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Approvals service is unavailable.');
  });

  it('shows a clear permission message on a 403 list', async () => {
    renderInbox(fakeWith([], undefined, { pendingError: new ApiError('Forbidden', 403, 'forbidden') }));
    expect(await screen.findByRole('alert')).toHaveTextContent('You do not have permission to view approvals.');
  });

  it('contains no placeholder assignee or 503 copy', async () => {
    renderInbox(fakeWith([makeApprovalTask()]));
    await screen.findByText('Manager sign-off');
    expect(document.body.textContent).not.toMatch(/dev.approver|returns 503/i);
  });
});

describe('ApprovalInboxPage decision dialog', () => {
  /** Opens the dialog for the default task. */
  async function openDialog(client: FakeApprovalClient) {
    renderInbox(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Review approval: Manager sign-off' }));
    return screen.findByRole('dialog');
  }

  it('shows run input and preceding output as returned (formatted with whitespace only), with the truncated notice', async () => {
    const task = makeApprovalTask();
    const dialog = await openDialog(
      fakeWith([task], undefined, {
        details: { [task.taskId]: makeApprovalDetail(task, { runInputJson: '{"claimId":"C-1"}', precedingOutputJson: '{"score":1}', truncated: true }) },
      }),
    );
    expect(await within(dialog).findByTestId('approval-run-input')).toHaveTextContent('"claimId": "C-1"');
    expect(within(dialog).getByTestId('approval-preceding-output')).toHaveTextContent('"score": 1');
    expect(within(dialog).getByTestId('approval-truncated')).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: task.runId })).toHaveAttribute('href', `/runs/${task.runId}`);
  });

  it('shows "Not available" for missing context and no truncated notice when nothing was shortened', async () => {
    const task = makeApprovalTask();
    const dialog = await openDialog(
      fakeWith([task], undefined, { details: { [task.taskId]: makeApprovalDetail(task, { runInputJson: null, precedingOutputJson: null }) } }),
    );
    await waitFor(() => expect(within(dialog).getByTestId('approval-run-input')).toHaveTextContent('Not available.'));
    expect(within(dialog).queryByTestId('approval-truncated')).toBeNull();
  });

  it('shows a 404 for the detail in words', async () => {
    const dialog = await openDialog(fakeWith([makeApprovalTask()], undefined, { detailError: new ApiError('gone', 404, 'not-found') }));
    expect(await within(dialog).findByTestId('approval-detail-error')).toHaveTextContent('This approval no longer exists.');
  });

  it('shows a 403 for the detail in words', async () => {
    const dialog = await openDialog(fakeWith([makeApprovalTask()], undefined, { detailError: new ApiError('no', 403, 'forbidden') }));
    expect(await within(dialog).findByTestId('approval-detail-error')).toHaveTextContent('You do not have permission to read this approval.');
  });

  it('approves with the decision recorded', async () => {
    const client = fakeWith([makeApprovalTask()]);
    const dialog = await openDialog(client);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Submit decision' }));
    expect(await within(dialog).findByText('Decision recorded.')).toBeInTheDocument();
    expect(client.resolveCalls).toEqual([{ taskId: 'task-1', decision: 'approved', comment: undefined }]);
  });

  it('requires a comment to reject and says the run will be cancelled', async () => {
    const client = fakeWith([makeApprovalTask()]);
    const dialog = await openDialog(client);
    fireEvent.click(within(dialog).getByLabelText('Reject'));
    expect(within(dialog).getByText('Rejecting ends the run as Cancelled.')).toBeInTheDocument();
    const submit = within(dialog).getByRole('button', { name: 'Submit decision' });
    expect(submit).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText(/Comment/), { target: { value: 'Amount is wrong' } });
    expect(submit).toBeEnabled();
    fireEvent.click(submit);
    await waitFor(() => expect(client.resolveCalls).toEqual([{ taskId: 'task-1', decision: 'rejected', comment: 'Amount is wrong' }]));
  });

  it('styles Submit as danger when Reject is selected and as primary when Approve is selected', async () => {
    const dialog = await openDialog(fakeWith([makeApprovalTask()]));
    const submit = within(dialog).getByRole('button', { name: 'Submit decision' });
    expect(submit).toHaveClass('btn-primary');
    expect(submit).not.toHaveClass('btn-danger');
    fireEvent.click(within(dialog).getByLabelText('Reject'));
    expect(submit).toHaveClass('btn-danger');
    expect(submit).not.toHaveClass('btn-primary');
    fireEvent.click(within(dialog).getByLabelText('Approve'));
    expect(submit).toHaveClass('btn-primary');
  });

  it('tells a second resolver the task was already handled, not a generic error', async () => {
    const client = fakeWith([makeApprovalTask()], () => {
      throw new ApiError('Approval task has already been resolved.', 409, 'already-resolved');
    });
    const dialog = await openDialog(client);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Submit decision' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('This task was already resolved by someone else.');
    expect(within(dialog).getByRole('button', { name: 'Submit decision' })).toBeDisabled();
  });

  it('shows a 403 on resolve as not allowed, and keeps the task pending', async () => {
    const client = fakeWith([makeApprovalTask()], () => {
      throw new ApiError('Forbidden', 403, 'forbidden');
    });
    const dialog = await openDialog(client);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Submit decision' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent(/not allowed to decide/i);
    expect(within(dialog).getByRole('button', { name: 'Submit decision' })).toBeEnabled();
  });

  it('shows a 404 on resolve as gone', async () => {
    const client = fakeWith([makeApprovalTask()], () => {
      throw new ApiError('nope', 404, 'not-found');
    });
    const dialog = await openDialog(client);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Submit decision' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent(/no longer exists/i);
  });

  it('closes on Escape', async () => {
    const dialog = await openDialog(fakeWith([makeApprovalTask()]));
    fireEvent.keyDown(document, { key: 'Escape' });
    await waitFor(() => expect(dialog).not.toBeInTheDocument());
  });
});

describe('ApprovalInboxPage resolved view', () => {
  const decided = makeApprovalTask({
    taskId: 'done-1',
    status: 'Resolved',
    decision: 'Rejected',
    resolvedByName: 'Jordan Lee',
    comment: 'Amount is wrong',
    resolvedAt: new Date('2026-11-07T10:30:00Z'),
  });
  const cancelled = makeApprovalTask({ taskId: 'done-2', status: 'Cancelled', nodeName: 'Second gate', resolvedAt: new Date('2026-11-07T11:00:00Z') });

  it('lists decision, resolver, comment and time, and says a cancelled task closed with the run', async () => {
    renderInbox(fakeWith([], undefined, { resolved: [decided, cancelled] }), '/approvals?view=completed');
    const row = await screen.findByTestId('resolved-row-done-1');
    expect(row).toHaveTextContent('Rejected');
    expect(row).toHaveTextContent('Jordan Lee');
    expect(row).toHaveTextContent('Amount is wrong');
    expect(row).toHaveTextContent(decided.resolvedAt!.toLocaleString());
    expect(screen.getByTestId('resolved-row-done-2')).toHaveTextContent('Closed with the run');
  });

  it('shows the empty state', async () => {
    renderInbox(fakeWith([]), '/approvals?view=completed');
    expect(await screen.findByText('No completed approvals yet.')).toBeInTheDocument();
  });

  it('shows an error and a 403 in words', async () => {
    const { unmount } = renderInbox(fakeWith([], undefined, { resolvedError: new ApiError('Approvals service is unavailable.', 503, 'service-unavailable') }), '/approvals?view=completed');
    expect(await screen.findByRole('alert')).toHaveTextContent('Approvals service is unavailable.');
    unmount();
    renderInbox(fakeWith([], undefined, { resolvedError: new ApiError('Forbidden', 403, 'forbidden') }), '/approvals?view=completed');
    expect(await screen.findByRole('alert')).toHaveTextContent('You do not have permission to view approvals.');
  });

  it('switches views from the tabs', async () => {
    renderInbox(fakeWith([makeApprovalTask()], undefined, { resolved: [decided] }));
    await screen.findByText('Manager sign-off');
    fireEvent.click(screen.getByRole('tab', { name: 'Completed' }));
    expect(await screen.findByTestId('resolved-row-done-1')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Completed' })).toHaveAttribute('aria-selected', 'true');
    fireEvent.click(screen.getByRole('tab', { name: /^Inbox/ }));
    expect(await screen.findByRole('button', { name: 'Review approval: Manager sign-off' })).toBeInTheDocument();
  });
});

/** Shows the router's current search string so a test can read the URL. */
function SearchProbe() {
  return <output data-testid="search">{useLocation().search}</output>;
}

describe('ApprovalInboxPage view URL', () => {
  /** Renders the inbox at an entry URL with the location probe beside it. */
  function renderWithProbe(entry: string) {
    return render(
      <AuthContextTestHarness session={SESSION} permissions={[PERMISSIONS.approvalsResolve]}>
        <ClientProvider clients={{ approvalClient: fakeWith([makeApprovalTask()]), projectClient: new FakeProjectClient() }}>
          <MemoryRouter initialEntries={[entry]}>
            <ApprovalInboxPage />
            <SearchProbe />
          </MemoryRouter>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
  }

  it('choosing Inbox clears every query parameter and choosing Completed sets only ?view=completed', async () => {
    renderWithProbe('/approvals?view=completed&other=1');
    fireEvent.click(await screen.findByRole('tab', { name: /^Inbox/ }));
    expect(screen.getByTestId('search')).toHaveTextContent('');
    expect(screen.getByTestId('search').textContent).toBe('');
    fireEvent.click(screen.getByRole('tab', { name: 'Completed' }));
    expect(screen.getByTestId('search').textContent).toBe('?view=completed');
  });
});

describe('ApprovalInboxPage resolve permission', () => {
  it('lets a holder of the approval-resolve permission open a task to review', async () => {
    renderInbox(fakeWith([makeApprovalTask()]));
    expect(await screen.findByRole('button', { name: 'Review approval: Manager sign-off' })).toBeEnabled();
  });

  it('disables Review without the approval-resolve permission, so no resolve dialog can open', async () => {
    renderInbox(fakeWith([makeApprovalTask()]), '/approvals', [PERMISSIONS.runsView]);
    const review = await screen.findByRole('button', { name: 'Review approval: Manager sign-off' });
    expect(review).toBeDisabled();
    fireEvent.click(review);
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});

describe('ApprovalInboxPage team view', () => {
  const mine = makeApprovalTask({ taskId: 'mine-1', nodeName: 'My step' });
  const theirs = makeApprovalTask({ taskId: 'other-1', nodeName: 'Their step', assignee: 'Sam Rivera', assigneeKind: 'user' });

  it('has the tabs and asks the server for the team scope', async () => {
    const client = fakeWith([mine], undefined, { team: [mine, theirs] });
    renderInbox(client, '/approvals?view=team');
    expect((await screen.findAllByRole('tab')).map((t) => t.textContent?.replace(/\d+(, \d+ waiting)?$/, ''))).toEqual(['Inbox', 'Team', 'Completed']);
    await screen.findByText('Their step');
    expect(client.pageCalls).toContainEqual({ list: 'team', page: 1, pageSize: expect.any(Number) });
  });

  it('lets the caller review their own task and shows the others read-only with a plain note', async () => {
    renderInbox(fakeWith([mine], undefined, { team: [mine, theirs] }), '/approvals?view=team');
    expect(await screen.findByTestId('someone-else-other-1')).toHaveTextContent('Assigned to someone else');
    expect(screen.getByRole('button', { name: 'Review approval: My step' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Review approval: Their step' })).toBeNull();
    expect(within(screen.getByTestId('approval-row-other-1')).getByText('Sam Rivera')).toBeInTheDocument();
  });

  it('writes only ?view=team when the Team tab is chosen', async () => {
    render(
      <AuthContextTestHarness session={SESSION} permissions={[PERMISSIONS.approvalsResolve]}>
        <ClientProvider clients={{ approvalClient: fakeWith([mine]), projectClient: new FakeProjectClient() }}>
          <MemoryRouter initialEntries={['/approvals']}>
            <ApprovalInboxPage />
            <SearchProbe />
          </MemoryRouter>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
    fireEvent.click(await screen.findByRole('tab', { name: 'Team' }));
    expect(screen.getByTestId('search').textContent).toBe('?view=team');
  });
});
