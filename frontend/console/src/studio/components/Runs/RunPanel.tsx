// File: RunPanel.tsx
// The bottom drawer behind the toolbar's "Run" button: launch a run of the PROMOTED version with a
// JSON input, then watch it live - overall status, outcome and failure reason, the per-node
// timeline, and, for a run paused on a person, who it is waiting on and the SLA. The same data
// drives the status badges on the canvas nodes (the page passes the session's timeline to
// GraphCanvas), so this panel and the canvas never disagree.
//
// What is and is not shown is deliberate: only facts the engine recorded appear. A node with no row
// has not run yet, or is an orchestration-level node (wait, fork/join, for-each, sub-workflow)
// which the engine runs inline without a per-node record - the footer says so rather than guessing.

import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import type { IVersionsClient, PromotionOverview } from '../../api/versionsClient';
import {
  RUN_ENVIRONMENT,
  canCancelRun,
  formatDuration,
  latestStepByNode,
  parseRunInput,
  resolveRunTarget,
  slaText,
  stepDurationMs,
  toVisual,
  visualLabel,
  type NodeRunVisual,
  type RunNodeStepDto,
} from '../../domain/runs/runView';
import type { RunSessionControls, RunSessionState } from '../../state/useRunSession';

/** Tailwind token classes per visual - tokens only, never literal colors. */
const DOT_CLASS: Record<NodeRunVisual, string> = {
  running: 'bg-accent motion-safe:animate-pulse',
  succeeded: 'bg-success',
  failed: 'bg-danger',
  'waiting-approval': 'bg-warning motion-safe:animate-pulse',
  waiting: 'bg-warning',
};

/** Props for {@link RunPanel}. */
export interface RunPanelProps {
  readonly workflowId: string;
  readonly versionsClient: IVersionsClient;
  readonly session: RunSessionState;
  readonly controls: RunSessionControls;
  /** True when the canvas differs from the last saved version - the run will not include those edits. */
  readonly hasUnsavedChanges: boolean;
  /** Bumped by the page after a save/promote so the promoted-version lookup refreshes. */
  readonly refreshKey: string | null;
  readonly onOpenPromote: () => void;
  readonly onClose: () => void;
  /** Selects a node on the canvas (clicking a timeline row). */
  readonly onSelectNode: (nodeId: string) => void;
}

/** Re-renders once a second while `active`, so "running for 12 s" counts up. */
function useNow(active: boolean): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!active) return;
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [active]);
  return now;
}

/** Launch and live-follow runs of the open workflow. */
export function RunPanel(props: RunPanelProps) {
  const { workflowId, versionsClient, session, controls, hasUnsavedChanges, refreshKey, onOpenPromote, onClose, onSelectNode } = props;
  const [overview, setOverview] = useState<PromotionOverview | null>(null);
  const [overviewError, setOverviewError] = useState<string | null>(null);
  const [overviewLoading, setOverviewLoading] = useState(false);
  const [recheck, setRecheck] = useState(0);
  const [inputText, setInputText] = useState('{\n  \n}');
  const [inputError, setInputError] = useState<string | null>(null);

  useEffect(() => {
    if (!workflowId) return;
    let cancelled = false;
    setOverviewLoading(true);
    setOverviewError(null);
    versionsClient
      .getPromotionOverview(workflowId)
      .then((o) => {
        if (!cancelled) setOverview(o);
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setOverview(null);
          setOverviewError(err instanceof Error ? err.message : 'Could not read which version is promoted.');
        }
      })
      .finally(() => {
        if (!cancelled) setOverviewLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [workflowId, versionsClient, refreshKey, recheck]);

  const target = useMemo(() => resolveRunTarget(overview), [overview]);
  const timeline = session.timeline;
  const active = session.phase === 'starting' || session.phase === 'watching';
  const now = useNow(active);
  const busy = session.phase === 'starting';

  /** Starts a real run with the input the author entered, refusing input that isn't valid JSON before any request is made. */
  function handleRun(): void {
    const parsed = parseRunInput(inputText);
    if (!parsed.ok) {
      setInputError(parsed.error);
      return;
    }
    setInputError(null);
    void controls.start(parsed.json);
  }

  const steps = timeline?.nodes ?? [];
  const latest = useMemo(() => latestStepByNode(steps), [steps]);
  const runningForMs = timeline?.startedAt ? Math.max(0, now - Date.parse(timeline.startedAt)) : null;
  const sla = timeline?.approval ? slaText(timeline.approval.slaDeadline, now) : null;

  return (
    <section className="max-h-[50%] overflow-y-auto border-t border-line bg-surface-2 p-3" aria-label="Run" data-testid="run-panel">
      <div className="mb-3 flex items-center gap-2">
        <h2 className="text-sm font-semibold text-ink">Run</h2>
        <span className="text-xs text-ink-muted">Runs the version promoted to {RUN_ENVIRONMENT}, never the draft on the canvas.</span>
        <div className="flex-1" />
        {session.phase !== 'idle' && (
          <button type="button" onClick={controls.clear} className="text-xs text-ink-soft underline" data-testid="run-clear">
            Clear run
          </button>
        )}
        <button type="button" onClick={onClose} aria-label="Close run panel" className="text-xs text-ink-soft underline">
          Close
        </button>
      </div>

      {!workflowId ? (
        <p className="text-xs text-ink-muted">Open a workflow to run it.</p>
      ) : (
        <div className="flex flex-col gap-3">
          {/* --- launcher --- */}
          <div className="rounded-md border border-line bg-surface p-3">
            {overviewLoading && !overview ? (
              <p className="text-xs text-ink-muted">Checking which version is promoted…</p>
            ) : overviewError ? (
              <p className="text-xs text-danger" role="alert">
                {overviewError}{' '}
                <button type="button" className="underline" onClick={() => setRecheck((n) => n + 1)}>
                  Retry
                </button>
              </p>
            ) : !target.canRun ? (
              <div className="flex flex-col gap-2" data-testid="run-not-promoted">
                <p className="text-sm text-ink" role="status">
                  {target.reason}
                </p>
                <div className="flex gap-2">
                  <button type="button" onClick={onOpenPromote} className="rounded-md bg-accent px-3 py-1 text-sm text-accent-ink" data-testid="run-open-promote">
                    Open Promote
                  </button>
                  <button type="button" onClick={() => setRecheck((n) => n + 1)} className="rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink">
                    I promoted one - check again
                  </button>
                </div>
              </div>
            ) : (
              <div className="flex flex-col gap-2">
                <p className="text-sm text-ink">
                  Will run <span className="font-semibold">version {target.versionNumber}</span> (promoted to {RUN_ENVIRONMENT}).
                </p>
                {hasUnsavedChanges && (
                  <p className="text-xs text-warning" role="status" data-testid="run-unsaved-warning">
                    The canvas has changes that are not in version {target.versionNumber}. They will not run until you save and promote them.
                  </p>
                )}
                <label className="text-xs text-ink-soft" htmlFor="run-input">
                  Run input (JSON)
                </label>
                <textarea
                  id="run-input"
                  value={inputText}
                  onChange={(e) => {
                    setInputText(e.target.value);
                    setInputError(null);
                  }}
                  rows={4}
                  spellCheck={false}
                  className="w-full rounded-sm border border-border bg-surface p-2 font-mono text-xs text-ink"
                  data-testid="run-input"
                />
                {inputError && (
                  <p className="text-xs text-danger" role="alert" data-testid="run-input-error">
                    {inputError}
                  </p>
                )}
                <div className="flex items-center gap-2">
                  <button
                    type="button"
                    onClick={handleRun}
                    disabled={busy}
                    className="rounded-md bg-accent px-3 py-1 text-sm text-accent-ink disabled:opacity-50"
                    data-testid="run-start"
                  >
                    {busy ? 'Starting…' : `Run version ${target.versionNumber}`}
                  </button>
                  {session.startError && (
                    <span className="text-xs text-danger" role="alert" data-testid="run-start-error">
                      {session.startError}
                    </span>
                  )}
                </div>
              </div>
            )}
          </div>

          {/* --- live run --- */}
          {session.runId && (
            <div className="rounded-md border border-line bg-surface p-3" data-testid="run-live">
              <div className="mb-2 flex flex-wrap items-center gap-2">
                <span className="text-sm font-semibold text-ink">{timeline?.status ?? 'Starting'}</span>
                {timeline?.isTerminal && timeline.outcome && (
                  <span
                    className={`rounded-sm px-1.5 py-0.5 text-xs ${timeline.outcome === 'Succeeded' ? 'bg-success-tint text-success' : 'bg-danger-tint text-danger'}`}
                    data-testid="run-outcome"
                  >
                    {timeline.outcome}
                  </span>
                )}
                {runningForMs !== null && !timeline?.isTerminal && <span className="text-xs text-ink-muted">running for {formatDuration(runningForMs)}</span>}
                {timeline?.isTerminal && timeline.startedAt && timeline.completedAt && (
                  <span className="text-xs text-ink-muted">took {formatDuration(Date.parse(timeline.completedAt) - Date.parse(timeline.startedAt))}</span>
                )}
                {timeline?.cancellationRequested && !timeline.isTerminal && (
                  <span className="rounded-sm bg-warning-tint px-1.5 py-0.5 text-xs text-warning" role="status" data-testid="run-cancellation-requested">
                    Cancellation requested
                  </span>
                )}
                <div className="flex-1" />
                {timeline && canCancelRun(timeline.status, timeline.cancellationRequested ?? false) && (
                  <button
                    type="button"
                    onClick={() => void controls.cancel()}
                    disabled={session.cancelling}
                    className="rounded-sm border border-danger px-2 py-0.5 text-xs text-danger disabled:opacity-50"
                    data-testid="run-cancel"
                  >
                    {session.cancelling ? 'Requesting…' : 'Cancel run'}
                  </button>
                )}
                <Link to={`/runs/${session.runId}`} className="text-xs text-accent underline">
                  Open run details
                </Link>
              </div>

              {timeline?.isTerminal && timeline.outcome && timeline.outcome !== 'Succeeded' && (
                <p className="mb-2 rounded-sm border border-danger bg-danger-tint px-2 py-1 text-xs text-ink" role="alert" data-testid="run-failure-reason">
                  {timeline.outcome === 'Cancelled' ? 'This run was cancelled.' : 'This run failed.'} {timeline.outcomeSummary ?? 'No reason was recorded.'}
                </p>
              )}
              {timeline?.isTerminal && timeline.outcome === 'Succeeded' && timeline.outcomeSummary && (
                <p className="mb-2 text-xs text-ink-soft">{timeline.outcomeSummary}</p>
              )}

              {timeline?.approval && sla && (
                <div className="mb-2 flex items-start gap-3 rounded-md border border-warning bg-warning-tint px-3 py-2" role="status" data-testid="run-waiting-approval">
                  <span aria-hidden="true" className="mt-1 h-2.5 w-2.5 flex-none rounded-full bg-warning motion-safe:animate-pulse" />
                  <div className="flex flex-col gap-0.5">
                    <p className="text-sm font-medium text-ink">
                      Paused - waiting on <span className="font-semibold">{timeline.approval.assigneeRule}</span> to approve at step{' '}
                      <span className="font-semibold">{timeline.approval.nodeId}</span>
                    </p>
                    <p className={`text-xs font-medium ${sla.overdue ? 'text-danger' : 'text-warning'}`}>
                      SLA {sla.text} ({new Date(timeline.approval.slaDeadline).toLocaleString()})
                    </p>
                    <Link to="/approvals" className="text-xs text-accent underline">
                      Open the approvals inbox
                    </Link>
                  </div>
                </div>
              )}
              {!timeline?.approval && steps.some((s) => s.state === 'WaitingOnApproval') && !timeline?.isTerminal && (
                <p className="mb-2 text-xs text-warning" role="status">
                  Paused - waiting for a person to approve. The approval task details are not available yet.
                </p>
              )}
              {timeline?.waitingUntilUtc && !timeline.isTerminal && (
                <p className="mb-2 text-xs text-ink-soft" role="status">
                  Waiting on a timer until {new Date(timeline.waitingUntilUtc).toLocaleTimeString()}.
                </p>
              )}

              {session.cancelError && (
                <p className="mb-2 text-xs text-danger" role="alert" data-testid="run-cancel-error">
                  {session.cancelError}
                </p>
              )}

              {session.pollWarning && (
                <p className="mb-2 text-xs text-warning" role="status">
                  {session.pollWarning}
                </p>
              )}

              {timeline && !timeline.historyAvailable && !timeline.isTerminal && (
                <p className="text-xs text-ink-muted" role="status" data-testid="run-no-history">
                  Queued. The Agent Runner has not picked this run up yet
                  {runningForMs !== null && runningForMs > 20_000 ? ' - if this stays here, check that the Agent Runner Worker is running.' : '.'}
                </p>
              )}

              {steps.length > 0 && (
                <ol className="flex flex-col divide-y divide-line" aria-label="Node timeline" data-testid="run-timeline">
                  {steps.map((step, i) => (
                    <StepRow key={`${step.nodeId}-${step.visit}-${i}`} step={step} nowMs={now} isLatest={latest.get(step.nodeId) === step} onSelect={() => onSelectNode(step.nodeId)} />
                  ))}
                </ol>
              )}
              <p className="mt-2 text-[11px] text-ink-muted">
                Per-node status comes from the engine's execution history. Transform, wait, fork/join, for-each and sub-workflow steps run inside the engine, so their rows appear once the run ends.
              </p>
            </div>
          )}
        </div>
      )}
    </section>
  );
}

/** One node in the run timeline. Clicking it selects that node on the canvas. */
function StepRow({ step, nowMs, isLatest, onSelect }: { step: RunNodeStepDto; nowMs: number; isLatest: boolean; onSelect: () => void }) {
  const visual = toVisual(step.state);
  const duration = stepDurationMs(step, nowMs);
  return (
    <li>
      <button type="button" onClick={onSelect} className="flex w-full items-start gap-2 py-1.5 text-left hover:bg-surface-2" data-testid={`run-step-${step.nodeId}`}>
        <span aria-hidden="true" className={`mt-1 h-2.5 w-2.5 flex-none rounded-full ${DOT_CLASS[visual]}`} />
        <span className="flex min-w-0 flex-1 flex-col">
          <span className="flex items-center gap-2 text-sm text-ink">
            <span className="truncate font-medium">{step.nodeId}</span>
            <span className="text-xs text-ink-muted">{step.nodeType}</span>
            {step.visit > 1 && <span className="text-xs text-ink-muted">visit {step.visit}</span>}
            {!isLatest && <span className="text-xs text-ink-muted">(earlier)</span>}
          </span>
          <span className={`text-xs ${visual === 'failed' ? 'text-danger' : 'text-ink-soft'}`}>
            {visualLabel(visual)}
            {duration !== null && ` · ${formatDuration(duration)}`}
            {step.errorCategory ? ` · ${step.errorCategory}` : ''}
          </span>
          {step.errorMessage && <span className="text-xs text-danger">{step.errorMessage}</span>}
          {!step.errorMessage && step.summary && <span className="truncate text-xs text-ink-muted">{step.summary}</span>}
        </span>
      </button>
    </li>
  );
}
