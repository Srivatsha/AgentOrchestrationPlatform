/**
 * File: RunDetailPage.test.tsx
 * Proves the AX requirement this chunk's brief calls out explicitly: a Paused run renders the
 * unambiguous "waiting on a specific person for a specific reason, with the SLA deadline shown"
 * banner -- not a bare status badge. Exercised here with fake clients because no `Paused` run
 * exists in the real seeded data today (verified directly: `execution.RunHistory` for the dev
 * tenant currently holds only `Completed`/`Running` rows), so this is the one place that
 * behavior can be proven at all; see `.claude/build-status.md`'s `build-console-ui` row and its
 * 2026-10-01 Escalation log entry for that caveat in full.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { RunDetailPage } from './RunDetailPage';
import { ClientProvider } from '../clients/ClientProvider';
import { AuthContextTestHarness } from '../auth/testHarness';
import { FakeApprovalClient, FakeWorkflowRunReadClient } from '../test/fakeClients';
import type { RunDetail } from '../api/types';

const pausedRun: RunDetail = {
  runId: 'run-paused-1',
  status: 'Paused',
  workflowVersionId: 'wf-1',
  startedAt: new Date(),
  completedAt: null,
  outputPayloadJson: null,
  timeline: [
    { id: 'started', label: 'Run started', timestamp: new Date(), status: 'Running', phase: 'complete' },
    { id: 'current', label: 'Paused - awaiting approval', timestamp: null, status: 'Paused', phase: 'current' },
  ],
};

/**
 * Renders `RunDetailPage` at `/runs/{runId}` with the given fake clients wired through
 * `ClientProvider`, inside an authenticated `AuthContextTestHarness` and a `MemoryRouter` routed
 * to the real `/runs/:runId` route -- so `useParams` resolves exactly as it would in the app.
 * @param runId The run id to navigate to; becomes the `:runId` route param `RunDetailPage` reads.
 * @param workflowRunReadClient The fake run-read client backing `useRunDetail`.
 * @param approvalClient The fake approval client backing the page's `useApprovalTasks` lookup.
 * @returns The Testing Library render result.
 */
function renderAt(runId: string, workflowRunReadClient: FakeWorkflowRunReadClient, approvalClient: FakeApprovalClient) {
  return render(
    <AuthContextTestHarness session={{ userId: 'u1', tenantId: 't1', role: 'Approver', expiresAtUtc: new Date() }}>
      <ClientProvider clients={{ workflowRunReadClient, approvalClient }}>
        <MemoryRouter initialEntries={[`/runs/${runId}`]}>
          <Routes>
            <Route path="/runs/:runId" element={<RunDetailPage />} />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
}

describe('RunDetailPage - paused HITL state', () => {
  it('renders the HitlWaitingBanner with assignee, reason, and SLA for a paused run with a matching task', async () => {
    const client = new FakeWorkflowRunReadClient(undefined, pausedRun);
    const approvalClient = new FakeApprovalClient([
      {
        taskId: 'task-1',
        runId: 'run-paused-1',
        assignee: 'jordan.lee',
        reason: 'Approve mainframe write-back for claim #48213',
        createdAt: new Date(),
        slaDueAt: new Date(Date.now() + 2 * 3_600_000),
        status: 'Pending',
      },
    ]);

    renderAt('run-paused-1', client, approvalClient);

    expect(await screen.findByText(/waiting on/i)).toBeInTheDocument();
    expect(screen.getByText('jordan.lee')).toBeInTheDocument();
    expect(screen.getByText(/Approve mainframe write-back/)).toBeInTheDocument();
    expect(screen.getByText(/SLA due in/i)).toBeInTheDocument();
    // Never ambiguous: a paused run must never read as merely "stuck" -- there is no plain
    // unexplained "Paused" badge rendered without this banner right alongside it.
    expect(screen.queryByText(/stuck/i)).not.toBeInTheDocument();
  });

  it('falls back to a generic paused notice when no matching task is found', async () => {
    const client = new FakeWorkflowRunReadClient(undefined, { ...pausedRun, runId: 'run-paused-2' });
    const approvalClient = new FakeApprovalClient([]);

    renderAt('run-paused-2', client, approvalClient);

    expect(await screen.findByText(/paused awaiting human approval/i)).toBeInTheDocument();
  });
});
