/**
 * File: RunDetailPage.tsx
 * REAL: fetches detail for one run from the real gateway (`GET /api/v1/runs/{runId}`), which is
 * not mocked under any configuration -- see `HttpWorkflowRunReadClient.getRunDetail`'s own header.
 * This page also looks up any pending approval task referencing this run (via the mock-backed
 * `listPendingTasks`, since the real list endpoint doesn't exist yet) purely to decide whether to
 * render `HitlWaitingBanner` -- a run detail page must never leave a Paused run looking merely
 * "stuck" (this chunk's AX requirement).
 */
import { useParams } from 'react-router-dom';
import { RunStatusBadge } from '../components/StatusBadge';
import { RunTimeline } from '../components/RunTimeline';
import { HitlWaitingBanner } from '../components/HitlWaitingBanner';
import { useRunDetail } from '../hooks/useRunDetail';
import { useApprovalTasks } from '../hooks/useApprovalTasks';
import { useAuth } from '../auth/AuthContext';

/**
 * Renders the run detail page for the `runId` route param: status, HITL waiting banner when
 * paused, metadata, output, and a derived timeline.
 * @returns The page element, or a loading/error/not-found state. Guarantees that a `Paused` run
 * is never rendered as a bare status badge -- it always carries either the specific
 * `HitlWaitingBanner` or an explicit "couldn't be loaded" notice, never silence.
 */
export function RunDetailPage() {
  const { runId } = useParams<{ runId: string }>();
  const { run, isLoading, error } = useRunDetail(runId);
  const { session } = useAuth();
  // The task-inbox assignee in this dev environment is fixed to "dev-approver" (see
  // `src/api/mocks/fixtures.ts`) rather than the signed-in user id, since the mock fixture data
  // is seeded against that name regardless of who happens to be signed in for this demo.
  const { tasks: pendingTasks } = useApprovalTasks(session ? 'dev-approver' : null);
  const waitingTask = run?.status === 'Paused' ? pendingTasks.find((t) => t.runId === run.runId) : undefined;

  if (isLoading) {
    return <p className="text-ink-soft text-sm">Loading run…</p>;
  }

  if (error) {
    return (
      <div className="flex flex-col gap-1">
        <p className="text-danger text-sm" role="alert">
          {error.message}
        </p>
        {error.kind === 'not-found' && (
          <p className="text-xs text-ink-muted">
            This run-detail call is always real (never mocked). A 404 here means this id doesn't exist, belongs to a
            different tenant, or -- if you reached this from the Runs list -- is one of that mock list's illustrative
            rows rather than a real `execution.RunHistory` row.
          </p>
        )}
      </div>
    );
  }

  if (!run) {
    return <p className="text-ink-soft text-sm">Run not found.</p>;
  }

  return (
    <div className="flex flex-col gap-4 max-w-2xl">
      <div className="flex items-center gap-3">
        <h1 className="text-xl font-display font-semibold text-ink font-mono">{run.runId}</h1>
        <RunStatusBadge status={run.status} />
      </div>

      {run.status === 'Paused' && (
        <>
          {waitingTask ? (
            <HitlWaitingBanner task={waitingTask} />
          ) : (
            <div role="status" className="rounded-md border border-warning bg-warning-tint px-4 py-3 text-sm text-ink">
              This run is paused awaiting human approval. The specific task couldn't be loaded.
            </div>
          )}
        </>
      )}

      <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-1 text-sm">
        <dt className="text-ink-soft">Workflow version</dt>
        <dd className="font-mono text-ink">{run.workflowVersionId}</dd>
        <dt className="text-ink-soft">Started</dt>
        <dd className="text-ink">{run.startedAt ? run.startedAt.toLocaleString() : '—'}</dd>
        <dt className="text-ink-soft">Completed</dt>
        <dd className="text-ink">{run.completedAt ? run.completedAt.toLocaleString() : '—'}</dd>
      </dl>

      {run.outputPayloadJson && (
        <div>
          <h2 className="text-sm font-medium text-ink-soft uppercase tracking-wide mb-1">Output</h2>
          <pre className="rounded-md border border-line bg-surface-2 p-3 text-xs font-mono overflow-x-auto">
            {run.outputPayloadJson}
          </pre>
        </div>
      )}

      <div>
        <h2 className="text-sm font-medium text-ink-soft uppercase tracking-wide mb-2">Timeline</h2>
        <p className="text-xs text-ink-muted mb-3">
          Derived from this run's summary fields; full per-node history will replay here once the Agent Runner/
          Executor exposes it.
        </p>
        <RunTimeline entries={run.timeline} />
      </div>
    </div>
  );
}
