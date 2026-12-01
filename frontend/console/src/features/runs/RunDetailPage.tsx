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
 * Updated 2026-11-11 (build-run-visualizer): the page is a split. The left pane draws the run on the workflow graph of
 * the version it executed (Studio's canvas, read-only, with a status overlay); the right pane is the existing details and
 * timeline. The divider can be dragged or moved with the arrow keys, the timeline can be collapsed, and the panes stack on
 * narrow screens. The selected step is held in the URL (`?step=`) and links graph and timeline both ways; a "Step details"
 * button (or selecting a node) opens a drawer that walks the run's steps with Previous and Next.
 * Updated 2026-11-20 (build-console-polish part 2a): the page is a detail page on the shared DetailPageLayout: breadcrumb "Runs / workflow name"
 * (the Runs step returns to the list the person came from), a white header (workflow name, a status chip from the run status badge mapping,
 * a one-line subtitle of start, duration, project and trigger, Step details / Cancel run / Run again top right), and a two-column Details card
 * at the top of the timeline pane (run id, version, project, trigger, times, the run this re-ran), so the graph keeps its width. The facts that used to head that pane are its rows.
 * The failure, waiting and cancellation notices sit in the layout's notice strip. The graph, drawer and timeline are unchanged. Display only.
 * Updated 2026-11-25 (build-run-readability): every run shows header totals (steps, agent steps, model calls, cost, duration) and, when there are any,
 * an Issues list above a small tab strip: "Run" (the existing graph and timeline split, kept mounted) and "Steps" (a grid of every step with expandable
 * details, `features/runs/steps`). Go to step on an issue switches to Steps and opens that row. Totals, issues and the grid share one read that follows the run live.
 */
import { useEffect, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { RUN_STATUS_BADGES } from '@/shared/ui/StatusBadgeRegistry';
import { RunNodeSteps } from './RunNodeSteps';
import { HitlWaitingBanner } from '@/features/approvals/HitlWaitingBanner';
import { assigneeFromRule, assigneeLabel } from '@/features/approvals/approvalFormat';
import { Button, DetailPageLayout, DetailsCard, Tabs, type DetailFact } from '@/shared/ui';
import { RunIssuesList, RunTotalsStrip } from './steps/RunIssues';
import { StepsGrid, type StepFocus } from './steps/StepsGrid';
import { useRunStepsView } from './steps/useRunStepsView';
import { stepKey } from './steps/stepFormat';
import type { RunIssueDto } from '@/shared/api/IRunStepsClient';
import { Dialog } from '@/shared/ui/Dialog';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { parseRunStatus } from '@/shared/api/mapping';
import type { RunStatus } from '@/shared/api/types';
import { useRunDetail } from './hooks/useRunDetail';
import { useRunTimeline } from './hooks/useRunTimeline';
import { useWaitingApproval } from './hooks/useWaitingApproval';
import { useCanUseApprovals } from '@/features/auth/approvalAccess';
import { useCanDo } from '@/features/auth/permissionMatrix';
import { JsonView } from '@/shared/ui/JsonView';
import { QueueItemEmailView } from './queues/QueueItemEmailView';
import { RunGraphPane } from './RunGraphPane';
import { RunStepDrawer } from './RunStepDrawer';
import { STEP_PARAM, parseStepParam, resolveSelectedStep, stepToParam } from './runStepSelection';
import { useRunGraph } from './hooks/useRunGraph';
import { deriveRunOverlay } from '@/features/studio/domain/runs/runOverlay';
import { deriveLoopProgress } from '@/features/studio/domain/runs/loopProgress';
import type { RunNodeStepDto } from '@/features/studio/domain/runs/runView';
import { IconChevronRight } from '@/shared/ui/icons';
import {
  RUN_ENVIRONMENT,
  canCancelRun,
  canRerunRun,
  formatDuration,
} from '@/features/studio/domain/runs/runView';

/** Width limits and keyboard step of the resizable timeline pane, in CSS pixels. */
const TIMELINE_MIN = 280;
const TIMELINE_MAX = 760;
const TIMELINE_DEFAULT = 420;
const TIMELINE_KEY_STEP = 24;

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
  const [searchParams, setSearchParams] = useSearchParams();
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [timelineWidth, setTimelineWidth] = useState(TIMELINE_DEFAULT);
  const [timelineCollapsed, setTimelineCollapsed] = useState(false);
  const dragRef = useRef<{ startX: number; startWidth: number } | null>(null);
  // Steps tab: the shared live read (totals, issues, grid), the open tab, the expanded rows and a scroll request.
  const stepsView = useRunStepsView(runId);
  const [tab, setTab] = useState<'run' | 'steps'>(() => (searchParams.get('tab') === 'steps' ? 'steps' : 'run'));
  const [expandedRows, setExpandedRows] = useState<ReadonlySet<string>>(new Set());
  const [stepFocus, setStepFocus] = useState<StepFocus | null>(null);

  // The graph of the exact version this run executed (undefined while the run itself is loading).
  const graphState = useRunGraph(run ? (run.workflowId ?? null) : undefined, run ? (run.workflowVersionId || null) : undefined);
  const overlay = useMemo(
    () => (graphState.status === 'ready' ? deriveRunOverlay(graphState.graph, timeline, timeline?.status ?? run?.status ?? '') : null),
    [graphState, timeline, run?.status],
  );
  // How far each For Each has got ("Row 6 of 8, 5 done, 0 failed" and the per-step pills), from the same timeline.
  const loopProgress = useMemo(() => (graphState.status === 'ready' ? deriveLoopProgress(graphState.graph, timeline) : undefined), [graphState, timeline]);
  // Node id to display name, from the same graph, for the Steps grid and the issue occurrence lines.
  const stepNames = useMemo(() => {
    const map = new Map<string, string>();
    if (graphState.status === 'ready') for (const n of graphState.graph.nodes) if (n.displayName) map.set(n.nodeId, n.displayName);
    return map;
  }, [graphState]);
  const allSteps = timeline?.nodes ?? [];
  const selection = parseStepParam(searchParams.get(STEP_PARAM));
  const selectedStep = resolveSelectedStep(selection, allSteps);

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

  /** Opens or closes one row, tool call or "show all" list of the Steps grid (kept across refreshes). */
  function toggleRow(key: string): void {
    setExpandedRows((prev) => {
      const next = new Set(prev);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  }

  /** Go to step: switch to the Steps tab, open the issue's row (and its tool call) and ask the grid to scroll to it. */
  function goToIssueStep(issue: RunIssueDto): void {
    const key = stepKey(issue);
    setTab('steps');
    setExpandedRows((prev) => {
      const next = new Set(prev);
      next.add(key);
      if (issue.toolCallIndex !== null && issue.toolCallIndex !== undefined) next.add(`${key}#tc${issue.toolCallIndex}`);
      return next;
    });
    setStepFocus((prev) => ({ key, nonce: (prev?.nonce ?? 0) + 1 }));
  }

  /** Writes the selected step to `?step=` (replacing, so Back still leaves the page), keeping the other parameters. */
  function setStepParam(value: string | null): void {
    setSearchParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (value) next.set(STEP_PARAM, value);
        else next.delete(STEP_PARAM);
        return next;
      },
      { replace: true },
    );
  }

  /** A node was clicked on the canvas: highlight it (and its timeline entry) and open its details. */
  function selectNode(nodeId: string): void {
    setStepParam(nodeId);
    setDrawerOpen(true);
  }

  /** A step was chosen in the timeline or the drawer: highlight it on the graph. */
  function selectStep(step: RunNodeStepDto): void {
    setStepParam(stepToParam(step, allSteps));
  }

  /** Opens the drawer on the selected step, or on the first recorded step when nothing is selected. */
  function openDetails(): void {
    if (!selection && allSteps.length > 0) setStepParam(stepToParam(allSteps[0], allSteps));
    setDrawerOpen(true);
  }

  /** Starts a pointer drag of the divider; the timeline is on the right, so dragging left widens it. */
  function startResize(e: React.PointerEvent<HTMLDivElement>): void {
    dragRef.current = { startX: e.clientX, startWidth: timelineWidth };
    e.currentTarget.setPointerCapture(e.pointerId);
  }

  /** Follows the pointer while the divider is held. */
  function moveResize(e: React.PointerEvent<HTMLDivElement>): void {
    const drag = dragRef.current;
    if (!drag) return;
    setTimelineWidth(Math.min(TIMELINE_MAX, Math.max(TIMELINE_MIN, drag.startWidth + (drag.startX - e.clientX))));
  }

  /** Ends the drag. */
  function endResize(e: React.PointerEvent<HTMLDivElement>): void {
    dragRef.current = null;
    if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
  }

  /** Arrow keys move the divider; Home and End jump to its limits. */
  function resizeKey(e: ReactKeyboardEvent<HTMLDivElement>): void {
    if (e.key === 'ArrowLeft') setTimelineWidth((w) => Math.min(TIMELINE_MAX, w + TIMELINE_KEY_STEP));
    else if (e.key === 'ArrowRight') setTimelineWidth((w) => Math.max(TIMELINE_MIN, w - TIMELINE_KEY_STEP));
    else if (e.key === 'Home') setTimelineWidth(TIMELINE_MAX);
    else if (e.key === 'End') setTimelineWidth(TIMELINE_MIN);
    else return;
    e.preventDefault();
  }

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
  const failedStepName = timeline?.failedStepName ?? run.failedStepName;
  const failureReason = timeline?.failureReason ?? run.failureReason;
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

  const badge = RUN_STATUS_BADGES[status];
  const durationText = durationMs !== null && Number.isFinite(durationMs) ? formatDuration(durationMs) : null;
  const subtitle = [
    startedAt ? `Started ${when(startedAt)}` : null,
    durationText ? `${isFinal ? 'took' : 'running for'} ${durationText}` : null,
    run.projectName,
    run.trigger,
  ]
    .filter(Boolean)
    .join(' · ');
  // One compact row: who started it, and (only when the Runner recorded it) where it ran and as whom.
  const originText = [
    run.startedBy?.label ? `Started by ${run.startedBy.label}` : null,
    run.ranOn ? `Ran on ${run.ranOn.machineName} (${run.ranOn.runnerId})` : null,
    run.ranOn ? `Run as ${run.ranOn.runAs}` : null,
  ]
    .filter(Boolean)
    .join(' · ');
  const facts: DetailFact[] = [
    { label: 'Run ID', value: run.runId, mono: true, wide: true },
    { label: 'Workflow version', value: run.workflowVersionNumber !== null ? `v${run.workflowVersionNumber}` : '—' },
    { label: 'Project', value: run.projectName ?? '—' },
    { label: 'Trigger', value: run.trigger ?? '—' },
    { label: 'Started', value: when(startedAt) },
    { label: 'Completed', value: when(completedAt) },
    { label: isFinal ? 'Took' : 'Running for', value: durationText ?? '—' },
    ...(run.rerunOfRunId
      ? [
          {
            label: 'Run again of',
            value: (
              <Link to={`/runs/${run.rerunOfRunId}`} state={{ from: backTo }} className="font-mono text-xs text-accent hover:underline">
                {run.rerunOfRunId}
              </Link>
            ),
          },
        ]
      : []),
  ];

  const dialogs = (
    <>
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
    </>
  );

  const notices = (
    <>
      {cancellationRequested && !timeline?.isTerminal && (
        <span className="w-fit rounded-sm bg-warning-tint px-2 py-0.5 text-xs font-medium text-warning" role="status" data-testid="cancellation-requested">
          Cancellation requested
        </span>
      )}
      {status === 'Failed' && failedStepName && (
        <p className="rounded-md border border-danger bg-danger-tint px-3 py-2 text-sm text-ink" role="alert" data-testid="run-failed-step">
          Failed at <span className="font-semibold">{failedStepName}</span>: {failureReason ?? 'No reason was recorded.'}
        </p>
      )}
      {status === 'Completed' && timeline?.isTerminal && timeline.outcome === 'Failed' && (
        <p className="rounded-md border border-warning bg-warning-tint px-3 py-2 text-sm text-ink" role="status" data-testid="run-business-exception">
          <span className="mr-2 rounded-sm bg-warning-tint px-2 py-0.5 text-xs font-medium text-warning" data-testid="run-business-exception-badge">Business exception</span>
          The run completed and its workflow ended on a failed outcome. {timeline.outcomeSummary ?? 'No reason was recorded.'}
        </p>
      )}
      {timeline?.isTerminal && timeline.outcome && timeline.outcome !== 'Succeeded' && !(status === 'Completed' && timeline.outcome === 'Failed') && !(status === 'Failed' && failedStepName) && (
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
      {run.resumedOn && (
        <p className="text-sm text-ink-soft" role="status" data-testid="run-resumed-on">
          Resumed on {run.resumedOn.machineName} after {run.resumedOn.after}
        </p>
      )}
      {timeline?.waitingUntilUtc && !timeline.isTerminal && (
        <p className="text-sm text-ink-soft" role="status">
          Waiting on a timer until {when(timeline.waitingUntilUtc)}.
        </p>
      )}
    </>
  );

  return (
    <DetailPageLayout
      crumbs={[{ label: 'Runs', to: backTo }]}
      current={title}
      title={title}
      chip={{ label: badge.label, tone: badge.tone === 'accent' ? 'info' : badge.tone }}
      subtitle={
        subtitle || originText ? (
          <>
            {subtitle}
            {originText && (
              <span className="block truncate" data-testid="run-origin">
                {originText}
              </span>
            )}
          </>
        ) : undefined
      }
      subtitleTitle={[subtitle, originText].filter(Boolean).join('\n')}
      actionsLabel="Run actions"
      actions={
        <>
          <Button variant="secondary" onClick={openDetails} aria-expanded={drawerOpen} data-testid="run-step-details">
            Step details
          </Button>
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
        </>
      }
      notices={notices}
      overlays={dialogs}
    >
      <div className="flex flex-col gap-3">
        {stepsView.data && <RunTotalsStrip totals={stepsView.data.totals} />}
        {stepsView.data && <RunIssuesList runId={run.runId} issues={stepsView.data.issues} onGoToStep={goToIssueStep} names={stepNames} />}
        <Tabs
          label="Run views"
          tabs={[
            { id: 'run', label: 'Run' },
            { id: 'steps', label: 'Steps', count: stepsView.data?.totals.steps },
          ]}
          value={tab}
          onChange={(id) => setTab(id === 'steps' ? 'steps' : 'run')}
        />
        {tab === 'steps' && <StepsGrid runId={run.runId} view={stepsView} expanded={expandedRows} onToggle={toggleRow} focus={stepFocus} names={stepNames} />}
      <div hidden={tab !== 'run'}>
      <div className="flex min-h-[28rem] flex-col gap-3 lg:h-[calc(100vh-21rem)] lg:flex-row lg:gap-0" data-testid="run-split">
        <section aria-label="Workflow graph" className="relative flex min-h-[24rem] min-w-0 flex-1 overflow-hidden rounded-md border border-border bg-surface" data-testid="run-graph-section">
          <RunGraphPane
            state={graphState}
            versionNumber={run.workflowVersionNumber}
            overlay={overlay}
            loopProgress={loopProgress}
            selectedNodeId={selection?.nodeId ?? null}
            onSelectNode={selectNode}
            onClearSelection={() => setStepParam(null)}
          >
            {drawerOpen && (
              <RunStepDrawer
                run={run}
                timeline={timeline}
                steps={allSteps}
                step={selectedStep}
                nodeId={selection?.nodeId ?? null}
                node={graphState.status === 'ready' && selection ? (graphState.graph.nodes.find((n) => n.nodeId === selection.nodeId) ?? null) : null}
                overlay={selection ? (overlay?.nodes.get(selection.nodeId) ?? null) : null}
                nowMs={nowMs}
                canUseApprovals={canUseApprovals}
                onSelectStep={selectStep}
                onClose={() => setDrawerOpen(false)}
              />
            )}
          </RunGraphPane>
        </section>

        {!timelineCollapsed && (
          <div
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize the timeline pane"
            aria-valuemin={TIMELINE_MIN}
            aria-valuemax={TIMELINE_MAX}
            aria-valuenow={timelineWidth}
            tabIndex={0}
            onPointerDown={startResize}
            onPointerMove={moveResize}
            onPointerUp={endResize}
            onPointerCancel={endResize}
            onKeyDown={resizeKey}
            data-testid="run-divider"
            className="mx-0.5 hidden w-1.5 flex-none cursor-col-resize rounded-sm bg-line hover:bg-accent-tint lg:block"
          />
        )}

        {timelineCollapsed ? (
          <div className="flex flex-none items-start">
            <Button variant="secondary" size="sm" onClick={() => setTimelineCollapsed(false)} aria-expanded={false} data-testid="timeline-expand">
              Show timeline
            </Button>
          </div>
        ) : (
          <section
            aria-label="Run details and timeline"
            style={{ '--timeline-w': `${timelineWidth}px` } as React.CSSProperties}
            className="flex min-w-0 flex-col gap-4 overflow-y-auto rounded-md border border-border bg-surface p-4 lg:w-[var(--timeline-w)] lg:flex-none"
            data-testid="run-timeline-pane"
          >
            <div className="flex justify-end">
              <Button variant="ghost" size="sm" onClick={() => setTimelineCollapsed(true)} aria-expanded data-testid="timeline-collapse">
                Collapse timeline <IconChevronRight size={14} />
              </Button>
            </div>
            <div className="flex-none">
              <DetailsCard facts={facts} columns={2} />
            </div>
            {(timeline?.inputPayloadJson ?? run.inputPayloadJson) && (
              <div>
                <h2 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Input</h2>
                <QueueItemEmailView payload={timeline?.inputPayloadJson ?? run.inputPayloadJson} />
                <JsonView value={timeline?.inputPayloadJson ?? run.inputPayloadJson} label="Run input" testId="run-input" />
              </div>
            )}

            {!(timeline?.inputPayloadJson ?? run.inputPayloadJson) && run.inputWithheld && (
              <div>
                <h2 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Input</h2>
                <p data-testid="run-input-withheld" className="text-sm text-ink-muted">Run input withheld: it could not be shown safely.</p>
              </div>
            )}

            {run.outputPayloadJson && (
              <div>
                <h2 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Output</h2>
                <JsonView value={run.outputPayloadJson} label="Run output" testId="run-output" />
              </div>
            )}

            {!run.outputPayloadJson && run.outputWithheld && (
              <div>
                <h2 className="mb-1 text-sm font-medium uppercase tracking-wide text-ink-soft">Output</h2>
                <p data-testid="run-output-withheld" className="text-sm text-ink-soft">Run output withheld: it could not be shown safely.</p>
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
                  <RunNodeSteps steps={steps} nowMs={nowMs} selectedStep={selectedStep} onSelectStep={selectStep} />
                  <p className="mt-3 text-[11px] text-ink-muted">
                    Steps come from the engine&apos;s execution history. Wait, fork/join, for-each and sub-workflow steps run inside the engine, so they have no row of their own.
                  </p>
                </>
              )}
            </div>
          </section>
        )}
      </div>
      </div>
      </div>
    </DetailPageLayout>
  );
}
