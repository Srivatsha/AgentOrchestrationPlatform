/**
 * File: RunStepDrawer.tsx
 * The "Step details" drawer of the run page. It shows one step of the run at a time and moves through
 * the run's steps in order with Previous and Next (and the Left and Right arrow keys while it has focus;
 * Escape closes it). "Logs" here means step details, never service log lines.
 *
 * What it shows is only what the Gateway actually serves for a run, already redacted there, with no "show raw"
 * control:
 * - status, node type, visit number and timing (started, finished, duration) from the run timeline;
 * - the step's own result summary and, on failure, its error category and message;
 * - for an approval step: assignee, SLA, and once decided the decision, resolver and comment;
 * - for the first and final steps, the run's input and output; for an approval, what the preceding step produced;
 * - for a workflow call: the called workflow, with the plain fact that it runs inside this run.
 * Where the Gateway records nothing (per-step payloads, attempts, model, tokens and cost) the drawer says so in
 * words rather than leaving a blank, so nobody mistakes a gap for an empty value.
 */
import { useEffect, useRef, type KeyboardEvent } from 'react';
import { Link } from 'react-router-dom';
import type { GraphNode } from '../../studio/domain/types';
import { RUN_OVERLAY_LABEL, type RunNodeOverlay } from '../../studio/domain/runs/runOverlay';
import { formatDuration, stepDurationMs, type RunNodeStepDto, type RunTimelineDto } from '../../studio/domain/runs/runView';
import type { RunDetail } from '../../api/types';
import { useStepApproval } from '../../hooks/useStepApproval';
import { Button, JsonView } from '../ui';
import { IconX } from '../icons';
import { RUN_BADGE } from '../../studio/components/Canvas/runBadgeStyle';
import { formatDueIn } from '../approvalFormat';

/** Props for {@link RunStepDrawer}. */
export interface RunStepDrawerProps {
  run: RunDetail;
  timeline: RunTimelineDto | null;
  /** Every step of the run, in the order the engine started them. */
  steps: readonly RunNodeStepDto[];
  /** The selected step, or null when the selected node has no recorded step (not reached). */
  step: RunNodeStepDto | null;
  /** The selected node id (set even when it has no step). */
  nodeId: string | null;
  /** The selected node as the pinned version's graph defines it, when the graph is loaded. */
  node: GraphNode | null;
  /** How the node is drawn on the canvas, to name the same state in words. */
  overlay: RunNodeOverlay | null;
  nowMs: number;
  canUseApprovals: boolean;
  /** Moves the selection to another step. */
  onSelectStep: (step: RunNodeStepDto) => void;
  onClose: () => void;
}

/** "13 Nov 2026, 10:04:12" style text for an ISO instant, or an em dash. */
function when(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

/** A labelled group inside the drawer. */
function Section({ title, children, testId }: { title: string; children: React.ReactNode; testId?: string }) {
  return (
    <section className="flex flex-col gap-1" data-testid={testId}>
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">{title}</h4>
      {children}
    </section>
  );
}

/**
 * Renders the drawer.
 * @param props See {@link RunStepDrawerProps}.
 * @returns A complementary region laid over the graph pane's right edge.
 * @remarks
 * Steps:
 * 1. On open, remember what had focus and move focus into the drawer; on close, give focus back.
 * 2. Find the step's place in the run (index of total) so Previous and Next walk the steps in order; with no step selected they jump to the ends.
 * 3. Show the sections that apply to the node type (see the file header), each with plain words where nothing was recorded.
 * 4. Left and Right arrows move between steps (not while typing), Escape closes.
 */
export function RunStepDrawer({ run, timeline, steps, step, nodeId, node, overlay, nowMs, canUseApprovals, onSelectStep, onClose }: RunStepDrawerProps) {
  const rootRef = useRef<HTMLElement>(null);
  const index = step ? steps.indexOf(step) : -1;
  const nodeType = step?.nodeType ?? node?.nodeType ?? null;
  const isApproval = nodeType === 'approval.human';
  const pendingTaskId = isApproval && timeline?.approval?.nodeId === nodeId ? timeline.approval.approvalTaskId : null;
  const approval = useStepApproval(run.runId, isApproval ? nodeId : null, pendingTaskId, canUseApprovals);

  useEffect(() => {
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    rootRef.current?.focus();
    return () => opener?.focus();
  }, []);

  const hasPrevious = steps.length > 0 && index !== 0;
  const hasNext = steps.length > 0 && index !== steps.length - 1;

  /** Selects the step before the current one (the last step when none is selected). */
  function previous(): void {
    if (!hasPrevious) return;
    onSelectStep(steps[index === -1 ? steps.length - 1 : index - 1]);
  }

  /** Selects the step after the current one (the first step when none is selected). */
  function next(): void {
    if (!hasNext) return;
    onSelectStep(steps[index === -1 ? 0 : index + 1]);
  }

  /** Arrow keys step through the run; Escape closes. Typing fields keep their own arrows. */
  function onKeyDown(e: KeyboardEvent<HTMLElement>): void {
    if (e.key === 'Escape') {
      e.stopPropagation();
      onClose();
      return;
    }
    if ((e.target as HTMLElement).closest('input, textarea, select')) return;
    if (e.key === 'ArrowLeft') {
      e.preventDefault();
      previous();
    } else if (e.key === 'ArrowRight') {
      e.preventDefault();
      next();
    }
  }

  const title = node?.displayName ?? nodeId ?? 'Step';
  const duration = step ? stepDurationMs(step, nowMs) : null;
  const isFirstStep = step !== null && steps.length > 0 && steps[0] === step;
  const isFinalStep = step !== null && (timeline?.finalNodeId ? timeline.finalNodeId === step.nodeId : false);
  const badge = overlay ? RUN_BADGE[overlay] : null;
  const workflowCallTarget = node?.nodeType === 'workflow.call' ? node.properties.TargetWorkflowId : undefined;

  return (
    <aside
      ref={rootRef}
      tabIndex={-1}
      aria-label="Step details"
      data-testid="run-step-drawer"
      onKeyDown={onKeyDown}
      className="absolute inset-y-0 right-0 z-20 flex w-full max-w-md flex-col border-l border-border bg-surface shadow-lg focus:outline-none sm:w-[26rem]"
    >
      <header className="flex items-start gap-2 border-b border-line px-4 py-3">
        <div className="min-w-0 flex-1">
          <h3 className="truncate font-display text-base font-semibold text-ink" data-testid="drawer-title">
            {title}
          </h3>
          <p className="flex flex-wrap items-center gap-x-2 text-xs text-ink-soft">
            {nodeType && <span className="font-mono">{nodeType}</span>}
            {step && step.visit > 1 && <span>visit {step.visit}</span>}
            {index >= 0 && (
              <span data-testid="drawer-position">
                Step {index + 1} of {steps.length}
              </span>
            )}
          </p>
        </div>
        <Button variant="ghost" size="icon-sm" onClick={onClose} aria-label="Close step details" title="Close (Esc)">
          <IconX size={16} />
        </Button>
      </header>

      <div className="flex items-center gap-2 border-b border-line px-4 py-2">
        <Button size="sm" onClick={previous} disabled={!hasPrevious} aria-label="Previous step" data-testid="drawer-previous">
          ‹ Previous
        </Button>
        <Button size="sm" onClick={next} disabled={!hasNext} aria-label="Next step" data-testid="drawer-next">
          Next ›
        </Button>
        <span className="ml-auto text-[11px] text-ink-muted">Arrow keys move between steps</span>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto px-4 py-3 text-sm">
        <Section title="Status">
          <p className="flex items-center gap-2 text-ink" data-testid="drawer-status">
            {overlay && badge && (
              <svg width="18" height="18" viewBox="-9 -9 18 18" aria-hidden="true">
                <circle r="8" className={badge.fill} />
                <path d={badge.glyph} className={badge.filledGlyph ? 'fill-surface stroke-surface' : 'stroke-surface'} fill={badge.filledGlyph ? undefined : 'none'} strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
              </svg>
            )}
            <span className="font-medium">{overlay ? RUN_OVERLAY_LABEL[overlay] : 'Unknown'}</span>
          </p>
          {!step && (
            <p className="text-ink-soft" data-testid="drawer-not-reached">
              The engine has recorded no step for this node. The run has not reached it, or it ran inside the engine and left no step of its own.
            </p>
          )}
        </Section>

        {step && (
          <Section title="Timing" testId="drawer-timing">
            <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-0.5">
              <dt className="text-ink-soft">Started</dt>
              <dd className="text-ink">{when(step.startedAt)}</dd>
              <dt className="text-ink-soft">Finished</dt>
              <dd className="text-ink">{step.completedAt ? when(step.completedAt) : 'Not finished'}</dd>
              <dt className="text-ink-soft">{step.completedAt ? 'Took' : 'Running for'}</dt>
              <dd className="text-ink">{duration !== null ? formatDuration(duration) : '—'}</dd>
              <dt className="text-ink-soft">Attempts</dt>
              <dd className="text-ink">
                {step.visit > 1 ? `Visit ${step.visit} of this step (a loop revisited it).` : 'First visit.'} The Gateway does not record each retry of a step.
              </dd>
            </dl>
          </Section>
        )}

        {step?.errorMessage || step?.errorCategory ? (
          <Section title="Error" testId="drawer-error">
            <p className="rounded-md border border-danger bg-danger-tint px-3 py-2 text-ink">
              {step.errorCategory && <span className="font-medium">{step.errorCategory}. </span>}
              {step.errorMessage ?? 'No message was recorded.'}
            </p>
          </Section>
        ) : null}

        {step?.summary && (
          <Section title="Result" testId="drawer-summary">
            <p className="text-ink">{step.summary}</p>
          </Section>
        )}

        {isApproval && (
          <Section title="Approval" testId="drawer-approval">
            {approval.status === 'loading' && <p className="text-ink-soft">Loading the approval…</p>}
            {approval.status === 'ready' && (
              <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-0.5">
                <dt className="text-ink-soft">Assignee</dt>
                <dd className="text-ink">{approval.task.assigneeKind === 'role' ? `Role ${approval.task.assignee}` : approval.task.assignee}</dd>
                <dt className="text-ink-soft">Raised</dt>
                <dd className="text-ink">{approval.task.createdAt.toLocaleString()}</dd>
                <dt className="text-ink-soft">SLA</dt>
                <dd className={approval.task.slaBreached ? 'font-medium text-danger' : 'text-ink'}>
                  {approval.task.slaDueAt.toLocaleString()}
                  {approval.task.status === 'Pending' ? ` (${formatDueIn(approval.task.slaDueAt, nowMs).text})` : ''}
                </dd>
                <dt className="text-ink-soft">Decision</dt>
                <dd className="text-ink" data-testid="drawer-decision">
                  {approval.task.decision ?? (approval.task.status === 'Pending' ? 'Waiting for a decision' : 'Closed without a decision')}
                </dd>
                {approval.task.resolvedAt && (
                  <>
                    <dt className="text-ink-soft">Resolved by</dt>
                    <dd className="text-ink">
                      {approval.task.resolvedByName ?? 'Unknown'} at {approval.task.resolvedAt.toLocaleString()}
                    </dd>
                  </>
                )}
                {approval.task.comment && (
                  <>
                    <dt className="text-ink-soft">Comment</dt>
                    <dd className="text-ink">{approval.task.comment}</dd>
                  </>
                )}
              </dl>
            )}
            {approval.status !== 'ready' && approval.status !== 'loading' && (
              <>
                {step?.state === 'WaitingOnApproval' && timeline?.approval ? (
                  <p className="text-ink" data-testid="drawer-approval-fallback">
                    Waiting on {timeline.approval.assigneeRule}. SLA {new Date(timeline.approval.slaDeadline).toLocaleString()} ({formatDueIn(new Date(timeline.approval.slaDeadline), nowMs).text}).
                  </p>
                ) : (
                  <p className="text-ink-soft" data-testid="drawer-approval-unavailable">
                    The decision, resolver and comment are not available to you
                    {canUseApprovals ? ' (no resolved task was found for this step).' : ' without the permission to use approvals.'}
                  </p>
                )}
              </>
            )}
          </Section>
        )}

        {isApproval && approval.status === 'ready' && approval.precedingOutputJson && (
          <Section title="Input to this step (output of the step before)" testId="drawer-input">
            <JsonView value={approval.precedingOutputJson} label="Output of the step before the approval" testId="drawer-input-json" maxHeightClass="max-h-48" />
            {approval.truncated && <p className="text-xs text-ink-muted">Shortened by the Gateway for display.</p>}
          </Section>
        )}

        {isFirstStep && (timeline?.inputPayloadJson ?? run.inputPayloadJson) && (
          <Section title="Run input (this is the first step)" testId="drawer-run-input">
            <JsonView value={timeline?.inputPayloadJson ?? run.inputPayloadJson} label="Run input" maxHeightClass="max-h-48" />
          </Section>
        )}

        {isFinalStep && run.outputPayloadJson && (
          <Section title="Run output (this is the final step)" testId="drawer-run-output">
            <JsonView value={run.outputPayloadJson} label="Run output" maxHeightClass="max-h-48" />
          </Section>
        )}

        {step && !isApproval && !isFirstStep && !isFinalStep && (
          <Section title="Input and output" testId="drawer-payload-note">
            <p className="text-ink-soft">The Gateway does not record the input and output of an individual step yet, so there is nothing to show here. The run&apos;s own input and output appear on its first and final steps.</p>
          </Section>
        )}

        {nodeType && (nodeType.startsWith('harness.') || nodeType.startsWith('agent.')) && (
          <Section title="Model, tokens and cost" testId="drawer-agent">
            <p className="text-ink-soft">Not recorded for this step. Model, token counts and cost appear here once the Gateway reports them.</p>
          </Section>
        )}

        {node?.nodeType === 'workflow.call' && (
          <Section title="Called workflow" testId="drawer-call">
            <p className="text-ink-soft">The called workflow runs inside this run. It does not have a run of its own, so its steps are not listed separately.</p>
            {workflowCallTarget && (
              <p>
                <Link to={`/workflow-studio?workflowId=${encodeURIComponent(workflowCallTarget)}`} className="font-mono text-xs text-accent hover:underline">
                  {workflowCallTarget}
                </Link>
              </p>
            )}
          </Section>
        )}
      </div>
    </aside>
  );
}
