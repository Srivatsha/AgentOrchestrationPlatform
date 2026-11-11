/**
 * File: RunDetailPage.tsx
 * One run, read from the Gateway: its summary (`GET /api/v1/runs/{id}`: workflow, version, project,
 * trigger, input, output) and Studio's shared timeline (`GET /api/v1/runs/{id}/timeline`: node steps,
 * failure reason, the approval it waits on, the cancellation fact). The timeline is followed live
 * until the run is final and pauses while the tab is hidden (`useRunTimeline`).
 *
 * Actions appear only where the run-state machine allows them: Cancel on a run that has not ended and
 * has no cancel already requested; Run again once it has ended. A requested cancel shows as the fact
 * "Cancellation requested" next to the real status, never as a status of its own. A paused run is
 * unambiguous: who it waits on (the real assignee when the viewer may read the task, else the timeline's
 * rule), at which step, and the SLA deadline.
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader and Toolbar; the cancel-run confirm is the danger button.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/runs`).
 */
import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom';
import { RunStatusBadge } from '../components/StatusBadge';
import { RunNodeSteps } from '../components/RunNodeSteps';
import { HitlWaitingBanner } from '../components/HitlWaitingBanner';
import { assigneeFromRule, assigneeLabel } from '../components/approvalFormat';
import { Button, PageHeader, Toolbar } from '../components/ui';
import { Dialog } from '../components/Dialog';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import { parseRunStatus } from '../api/mapping';
import type { RunStatus } from '../api/types';
import { useRunDetail } from '../hooks/useRunDetail';
import { useRunTimeline } from '../hooks/useRunTimeline';
import { useWaitingApproval } from '../hooks/useWaitingApproval';
import { useCanUseApprovals } from '../auth/approvalAccess';
import { useCanDo } from '../auth/permissionMatrix';
import {
  RUN_ENVIRONMENT,
  canCancelRun,
  canRerunRun,
  formatDuration,
} from '../studio/domain/runs/runView';

/** The most characters the Gateway accepts for a cancel reason. */
const MAX_REASON_LENGTH = 500;

/** Plain-words text for a refused action. */
function actionErrorText(err: unknown, fallback: string, forbidden: string): string {
  if (err instanceof ApiError) return err.status === 403 ? forbidden : err.message;
  return fallback;
}

/** "13 Nov 2026, 10:04:12" style text for a possibly-missing date, or an em dash. */
function when(iso: Date | string | null | undefined): string {
  if (!iso) return '—';
  const d = typeof iso === 'string' ? new Date(iso) : iso;
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

/**
 * Renders the run detail page for the `runId` route param.
 * @returns The page element with explicit loading, not-found, permission-denied and error states.
 * @remarks
 * Steps:
 * 1. Read the summary once and follow the timeline until the run is final.
 * 2. When the run becomes final, read the summary again so its output and end time appear.
 * 3. Show Cancel / Run again only where `canCancelRun` / `canRerunRun` allow; both confirm first.
 * 4. After an action, read the timeline immediately (cancel) or open the new run (run again).
 */
export function RunDetailPage() {
  const { runId } = useParams<{ runId: string }>();
  const location = useLocation();
  const navigate = useNavigate();
  const { runControlClient } = useClients();
  const { run, isLoading, error, refresh: refreshSummary } = useRunDetail(runId);
  const { timeline, error: timelineError, warning, paused, refresh: refreshTimeline } = useRunTimeline(runId);
  const canCancel = useCanDo('run.cancel');
  const canStart = useCanDo('run.rerun');
  const canUseApprovals = useCanUseApprovals();
  const waitingTask = useWaitingApproval(timeline?.approval?.approvalTaskId);
  const [dialog, setDialog] = useState<'cancel' | 'rerun' | null>(null);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());

  // Back returns to the exact list the person came from (its project tab and filters), else /runs.
  const backTo = (location.state as { from?: string } | null)?.from ?? '/runs';

  const isFinal = Boolean(timeline?.isTerminal);
  // The summary's output and end time only exist once the run ends: read it again at that moment.
  useEffect(() => {
    if (isFinal) refreshSummary();
  }, [isFinal, refreshSummary]);

  // Keeps "running for ..." and the SLA countdown moving between polls, while the run is live.
  useEffect(() => {
    if (isFinal) return;
    const id = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [isFinal]);

  if (isLoading) {
    return <p className="text-ink-soft text-sm">Loading run…</p>;
  }

  if (error) {
    return (
      <div className="flex flex-col gap-2">
        <Link to={backTo} className="text-sm text-accent hover:underline">
          Back to runs
        </Link>
        <p className="text-danger text-sm" role="alert">
          {error.status === 403
            ? 'You do not have permission to view this run.'
            : error.kind === 'not-found'
              ? 'This run was not found. It may not exist, or it belongs to another tenant.'
              : error.message}
        </p>
      </div>
    );
  }

  if (!run) {
    return <p className="text-ink-soft text-sm">Run not found.</p>;
  }

  // The timeline is fresher than the summary while the run is live; fall back if it names a status
  // this UI does not know.
  let status: RunStatus = run.status;
  if (timeline) {
    try {
      status = parseRunStatus(timeline.status);
    } catch {
      status = run.status;
    }
  }
  const cancellationRequested = timeline?.cancellationRequested ?? run.cancellationRequested;
  const startedAt = timeline?.startedAt ?? run.startedAt?.toISOString() ?? null;
  const completedAt = timeline?.completedAt ?? run.completedAt?.toISOString() ?? null;
  const steps = timeline?.nodes ?? [];
  const durationMs = startedAt ? (completedAt ? Date.parse(completedAt) : nowMs) - Date.parse(startedAt) : null;
  const title = run.workflowName ?? (run.workflowDeleted ? 'Deleted workflow' : 'Run');
  const showCancel = canCancel && canCancelRun(status, cancellationRequested);
  const showRerun = canStart && canRerunRun(status) && !run.workflowDeleted;

  /** Closes the open dialog and clears its form state. */
  function closeDialog(): void {
    setDialog(null);
    setReason('');
    setActionError(null);
    setBusy(false);
  }

  /** Asks the Gateway to cancel, then reads the run again so the fact shows at once. */
  async function confirmCancel(): Promise<void> {
    setBusy(true);
    setActionError(null);
    try {
      await runControlClient.cancelRun(run!.runId, reason.trim() || undefined);
      closeDialog();
      refreshTimeline();
    } catch (err) {
      if (err instanceof ApiError && err.status === 409) {
        // It ended while the dialog was open: nothing to cancel any more. Show the real state.
        closeDialog();
        refreshTimeline();
        refreshSummary();
        return;
      }
      setActionError(actionErrorText(err, 'Could not cancel the run.', 'You do not have permission to cancel runs.'));
      setBusy(false);
    }
  }

  /** Starts a new run from this one's input and opens it. */
  async function confirmRerun(): Promise<void> {
    setBusy(true);
    setActionError(null);
    try {
      const { runId: newRunId } = await runControlClient.rerun(run!.runId);
      closeDialog();
      navigate(`/runs/${newRunId}`, { state: { from: backTo } });
    } catch (err) {
      setActionError(actionErrorText(err, 'Could not start the run again.', 'You do not have permission to start runs.'));
      setBusy(false);
    }
  }

  return (
    <div className="flex max-w-3xl flex-col gap-4">
      <Link to={backTo} className="text-sm text-accent hover:underline">
        Back to runs
      </Link>

      <PageHeader
        help="runs"
        className="mb-0"
        title={
          <>
            {title}
            {run.workflowVersionNumber !== null && <span className="ml-2 text-base font-normal text-ink-soft">v{run.workflowVersionNumber}</span>}
          </>
        }
        subtitle={<span className="font-mono text-xs text-ink-muted">{run.runId}</span>}
        actions={
          <>
            <RunStatusBadge status={status} />
            {cancellationRequested && !timeline?.isTerminal && (
              <span className="rounded-sm bg-warning-tint px-2 py-0.5 text-xs font-medium text-warning" role="status" data-testid="cancellation-requested">
                Cancellation requested
              </span>
            )}
            {(showCancel || showRerun) && (
              <Toolbar label="Run actions">
                {showCancel && (
                  <Button variant="danger-text" className="border border-danger" onClick={() => setDialog('cancel')} data-testid="run-cancel">
                    Cancel run
                  </Button>
                )}
                {showRerun && (
                  <Button variant="primary" onClick={() => setDialog('rerun')} data-testid="run-again">
                    Run again
                  </Button>
                )}
              </Toolbar>
            )}
          </>
        }
      />

      {timeline?.isTerminal && timeline.outcome && timeline.outcome !== 'Succeeded' && (
        <p className="rounded-md border border-danger bg-danger-tint px-3 py-2 text-sm text-ink" role="alert" data-testid="run-failure-reason">
          {timeline.outcome === 'Cancelled' ? 'This run was cancelled.' : 'This run failed.'} {timeline.outcomeSummary ?? 'No reason was recorded.'}
        </p>
      )}

      {timeline?.approval && (
        <HitlWaitingBanner
          assignee={waitingTask ? assigneeLabel(waitingTask) : assigneeFromRule(timeline.approval.assigneeRule)}
          stepName={waitingTask?.nodeName ?? timeline.approval.nodeId}
          slaDeadline={new Date(timeline.approval.slaDeadline)}
          showInboxLink={canUseApprovals}
          nowMs={nowMs}
        />
      )}
      {status === 'Paused' && timeline && !timeline.approval && !timeline.isTerminal && (
        <p className="rounded-md border border-warning bg-warning-tint px-4 py-3 text-sm text-ink" role="status">
          This run is paused waiting for a person to approve. The approval task details are not available yet.
        </p>
      )}
      {timeline?.waitingUntilUtc && !timeline.isTerminal && (
        <p className="text-sm text-ink-soft" role="status">
          Waiting on a timer until {when(timeline.waitingUntilUtc)}.
        </p>
      )}

      <dl className="grid grid-cols-[auto,1fr] gap-x-6 gap-y-1 text-sm">
        <dt className="text-ink-soft">Workflow</dt>
        <dd className="text-ink">{run.workflowName ?? (run.workflowDeleted ? 'Deleted workflow' : '—')}</dd>
        <dt className="text-ink-soft">Version</dt>
        <dd className="text-ink">{run.workflowVersionNumber !== null ? `v${run.workflowVersionNumber}` : '—'}</dd>
        <dt className="text-ink-soft">Project</dt>
        <dd className="text-ink">{run.projectName ?? '—'}</dd>
        <dt className="text-ink-soft">Trigger</dt>
        <dd className="text-ink">{run.trigger ?? '—'}</dd>
        <dt className="text-ink-soft">Started</dt>
        <dd className="text-ink">{when(startedAt)}</dd>
        <dt className="text-ink-soft">Completed</dt>
        <dd className="text-ink">{when(completedAt)}</dd>
        <dt className="text-ink-soft">{isFinal ? 'Took' : 'Running for'}</dt>
        <dd className="text-ink">{durationMs !== null && Number.isFinite(durationMs) ? formatDuration(durationMs) : '—'}</dd>
        {run.rerunOfRunId && (
          <>
            <dt className="text-ink-soft">Run again of</dt>
            <dd>
              <Link to={`/runs/${run.rerunOfRunId}`} state={{ from: backTo }} className="font-mono text-xs text-accent hover:underline">
                {run.rerunOfRunId}
              </Link>
            </dd>
          </>
        )}
      </dl>

      {(timeline?.inputPayloadJson ?? run.inputPayloadJson) && (
        <div>
          <h2 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Input</h2>
          <pre className="overflow-x-auto rounded-md border border-line bg-surface-2 p-3 font-mono text-xs" data-testid="run-input">
            {timeline?.inputPayloadJson ?? run.inputPayloadJson}
          </pre>
        </div>
      )}

      {run.outputPayloadJson && (
        <div>
          <h2 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Output</h2>
          <pre className="overflow-x-auto rounded-md border border-line bg-surface-2 p-3 font-mono text-xs" data-testid="run-output">
            {run.outputPayloadJson}
          </pre>
        </div>
      )}

      <div>
        <h2 className="mb-2 text-sm font-medium uppercase tracking-wide text-ink-soft">Timeline</h2>
        {paused && !isFinal && (
          <p className="mb-2 text-xs text-ink-muted" role="status" data-testid="run-polling-paused">
            Live updates are paused while this tab is hidden. They resume when you return.
          </p>
        )}
        {warning && (
          <p className="mb-2 text-xs text-warning" role="status">
            {warning}
          </p>
        )}
        {timelineError ? (
          <p className="text-sm text-danger" role="alert">
            {timelineError.status === 403 ? 'You do not have permission to view this run’s timeline.' : timelineError.message}
          </p>
        ) : !timeline ? (
          <p className="text-sm text-ink-soft">Loading timeline…</p>
        ) : (
          <>
            {!timeline.historyAvailable && !timeline.isTerminal && (
              <p className="text-sm text-ink-soft" role="status" data-testid="run-no-history">
                Queued. The Agent Runner has not picked this run up yet.
              </p>
            )}
            {timeline.historyAvailable && steps.length === 0 && <p className="text-sm text-ink-soft">No node steps have been recorded yet.</p>}
            <RunNodeSteps steps={steps} nowMs={nowMs} />
            <p className="mt-3 text-[11px] text-ink-muted">
              Steps come from the engine&apos;s execution history. Wait, fork/join, for-each and sub-workflow steps run inside the engine, so they have no row of their own.
            </p>
          </>
        )}
      </div>

      {dialog === 'cancel' && (
        <Dialog title="Cancel this run?" onClose={closeDialog}>
          <div className="flex flex-col gap-3">
            <p className="text-sm text-ink">
              The step now running finishes, then cleanup runs and the run ends as Cancelled. Until then the run keeps its current status and shows
              &ldquo;Cancellation requested&rdquo;. This cannot be undone.
            </p>
            <div>
              <label className="field-label" htmlFor="cancel-reason">
                Reason (optional)
              </label>
              <textarea
                id="cancel-reason"
                className="field-input"
                rows={3}
                maxLength={MAX_REASON_LENGTH}
                value={reason}
                onChange={(e) => setReason(e.target.value)}
              />
            </div>
            {actionError && (
              <p className="text-sm text-danger" role="alert" data-testid="action-error">
                {actionError}
              </p>
            )}
            <div className="flex justify-end gap-2">
              <button type="button" className="btn-secondary" onClick={closeDialog}>
                Keep running
              </button>
              <button type="button" className="btn-danger" disabled={busy} onClick={() => void confirmCancel()} data-testid="confirm-cancel">
                {busy ? 'Requesting…' : 'Cancel run'}
              </button>
            </div>
          </div>
        </Dialog>
      )}

      {dialog === 'rerun' && (
        <Dialog title="Run again?" onClose={closeDialog}>
          <div className="flex flex-col gap-3">
            <p className="text-sm text-ink" data-testid="rerun-copy">
              This starts a <span className="font-semibold">new</span> run with this run&apos;s input, using the version{' '}
              <span className="font-semibold">currently promoted to {RUN_ENVIRONMENT}</span>
              {run.workflowVersionNumber !== null ? ` (this run used v${run.workflowVersionNumber}, which may no longer be the promoted one)` : ''}. This run is not
              changed.
            </p>
            {actionError && (
              <p className="text-sm text-danger" role="alert" data-testid="action-error">
                {actionError}
              </p>
            )}
            <div className="flex justify-end gap-2">
              <button type="button" className="btn-secondary" onClick={closeDialog}>
                Close
              </button>
              <button type="button" className="btn-primary" disabled={busy} onClick={() => void confirmRerun()} data-testid="confirm-rerun">
                {busy ? 'Starting…' : 'Run again'}
              </button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
