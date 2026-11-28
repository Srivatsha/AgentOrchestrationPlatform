// File: runView.ts
// Pure logic behind Studio's live run view: what the Gateway's run-timeline response means for the
// canvas and the run panel. Kept free of React so it is unit-tested directly. Nothing here invents
// status: a node with no entry in the timeline simply has no visual state (it has not run, or it is
// an orchestration-level node - wait, fork/join, for-each, sub-workflow - which run inline in the
// engine and leave no per-node record).

import type { PromotionOverview } from '../../api/versionsClient';

/** The environment Studio runs against. The Gateway serves exactly one (its `Gateway:Environment`, "Dev" by default) and never accepts one per request. */
export const RUN_ENVIRONMENT = 'Dev' as const;

/** One node execution, exactly as `GET /api/v1/runs/{id}/timeline` returns it. */
export interface RunNodeStepDto {
  nodeId: string;
  nodeType: string;
  visit: number;
  state: 'Running' | 'Succeeded' | 'Failed' | 'Waiting' | 'WaitingOnApproval';
  startedAt: string;
  completedAt: string | null;
  summary: string | null;
  errorCategory: string | null;
  errorMessage: string | null;
}

/** The pending approval a run is paused on. */
export interface RunApprovalWaitDto {
  approvalTaskId: string;
  nodeId: string;
  assigneeRule: string;
  createdAt: string;
  slaDeadline: string;
  slaBreached: boolean;
}

/** The whole timeline response. */
export interface RunTimelineDto {
  runId: string;
  status: string;
  isTerminal: boolean;
  outcome: 'Succeeded' | 'Failed' | 'Cancelled' | null;
  outcomeSummary: string | null;
  finalNodeId: string | null;
  startedAt: string | null;
  completedAt: string | null;
  nodes: RunNodeStepDto[];
  approval: RunApprovalWaitDto | null;
  waitingUntilUtc: string | null;
  historyAvailable: boolean;
  // Run context the Gateway adds so a run reads without a second call. All optional on the wire.
  workflowId?: string | null;
  workflowName?: string | null;
  workflowVersionNumber?: number | null;
  projectId?: string | null;
  projectName?: string | null;
  trigger?: string | null;
  rerunOfRunId?: string | null;
  /** A cancel was requested and the run has not ended yet. A fact, never a status. */
  cancellationRequested?: boolean;
  cancellationRequestedAt?: string | null;
  inputPayloadJson?: string | null;
  /** For a Failed run: the step it stopped on and that step's own message (additive; build-run-failure-status). */
  failedStepId?: string | null;
  failedStepName?: string | null;
  failureReason?: string | null;
}

/** How a node is drawn while a run is being watched. */
export type NodeRunVisual = 'running' | 'succeeded' | 'failed' | 'waiting-approval' | 'waiting';

/** The most recent execution of each node (a loop revisits nodes; the latest visit is what is current). */
export function latestStepByNode(nodes: readonly RunNodeStepDto[]): Map<string, RunNodeStepDto> {
  const map = new Map<string, RunNodeStepDto>();
  for (const step of nodes) {
    const existing = map.get(step.nodeId);
    if (!existing || step.visit >= existing.visit) map.set(step.nodeId, step);
  }
  return map;
}

/** Maps a step's server state to its canvas visual. */
export function toVisual(state: RunNodeStepDto['state']): NodeRunVisual {
  switch (state) {
    case 'Running':
      return 'running';
    case 'Succeeded':
      return 'succeeded';
    case 'Failed':
      return 'failed';
    case 'WaitingOnApproval':
      return 'waiting-approval';
    default:
      return 'waiting';
  }
}

/** Per-node canvas visuals for a timeline; empty when there is none. */
export function nodeVisuals(timeline: RunTimelineDto | null): Map<string, NodeRunVisual> {
  const visuals = new Map<string, NodeRunVisual>();
  if (!timeline) return visuals;
  for (const [nodeId, step] of latestStepByNode(timeline.nodes)) visuals.set(nodeId, toVisual(step.state));
  return visuals;
}

/** Short human text for a visual, used for tooltips and the aria label. */
export function visualLabel(visual: NodeRunVisual): string {
  switch (visual) {
    case 'running':
      return 'Running';
    case 'succeeded':
      return 'Succeeded';
    case 'failed':
      return 'Failed';
    case 'waiting-approval':
      return 'Waiting for a person to approve';
    default:
      return 'Waiting';
  }
}

/** "850 ms", "4.2 s", "3 min 5 s", "1 h 02 min". */
export function formatDuration(ms: number): string {
  if (!Number.isFinite(ms) || ms < 0) return '-';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  const totalSeconds = ms / 1000;
  if (totalSeconds < 10) return `${totalSeconds.toFixed(1)} s`;
  const seconds = Math.round(totalSeconds);
  if (seconds < 60) return `${seconds} s`;
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} min ${seconds % 60} s`;
  return `${Math.floor(minutes / 60)} h ${String(minutes % 60).padStart(2, '0')} min`;
}

/** How long a step took (or has been running, against `nowMs`), or null if its start is unreadable. */
export function stepDurationMs(step: RunNodeStepDto, nowMs: number): number | null {
  const start = Date.parse(step.startedAt);
  if (Number.isNaN(start)) return null;
  const end = step.completedAt ? Date.parse(step.completedAt) : nowMs;
  return Number.isNaN(end) ? null : Math.max(0, end - start);
}

/** "due in 3 h 20 min" / "overdue by 5 min" for an approval's SLA. */
export function slaText(slaDeadlineIso: string, nowMs: number): { text: string; overdue: boolean } {
  const deadline = Date.parse(slaDeadlineIso);
  if (Number.isNaN(deadline)) return { text: 'no readable SLA', overdue: false };
  const delta = deadline - nowMs;
  const span = slaSpan(Math.abs(delta));
  return delta < 0 ? { text: `overdue by ${span}`, overdue: true } : { text: `due in ${span}`, overdue: false };
}

/** SLA spans read in whole minutes ("5 min", "3 h 20 min"); seconds only matter inside the last minute. */
function slaSpan(ms: number): string {
  if (ms < 60_000) return 'less than a minute';
  const minutes = Math.round(ms / 60_000);
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
}

/**
 * Delay before the next timeline poll. Quick while a run is young (a short run should feel live),
 * backing off for long-lived ones (an approval can wait hours) so an open tab is not hammering the
 * Gateway. Terminal runs are never polled again, so no case here.
 */
export function nextPollDelayMs(elapsedMs: number): number {
  if (elapsed(elapsedMs) < 30_000) return 1500;
  if (elapsed(elapsedMs) < 120_000) return 3000;
  return 6000;
}

/** Keeps a duration from showing negative when client and server clocks disagree. */
function elapsed(ms: number): number {
  return Number.isFinite(ms) && ms > 0 ? ms : 0;
}

/** Result of validating the run-input text box. */
export type RunInputResult = { readonly ok: true; readonly json: string } | { readonly ok: false; readonly error: string };

/** Validates the run input: empty means `{}`; anything else must be valid JSON (any JSON value). */
export function parseRunInput(text: string): RunInputResult {
  const trimmed = text.trim();
  if (trimmed === '') return { ok: true, json: '{}' };
  try {
    JSON.parse(trimmed);
    return { ok: true, json: trimmed };
  } catch (err) {
    const detail = err instanceof Error ? err.message : 'not valid JSON';
    return { ok: false, error: `Run input must be valid JSON (${detail}).` };
  }
}

/** What the Run button may do, from the workflow's promotion state. */
export type RunTarget =
  | { readonly canRun: true; readonly versionNumber: number }
  | { readonly canRun: false; readonly reason: string };

/**
 * Decides whether the Run action has a promoted version to run. Running always executes the version
 * PROMOTED to `RUN_ENVIRONMENT`, never the draft on the canvas, so with nothing promoted there is
 * nothing to run and the author is pointed at Promote instead of being run something they did not choose.
 */
export function resolveRunTarget(overview: PromotionOverview | null): RunTarget {
  const env = overview?.environments.find((e) => e.environment === RUN_ENVIRONMENT);
  if (!env || env.versionId === null || env.versionNumber === null) {
    return {
      canRun: false,
      reason: `Nothing is promoted to ${RUN_ENVIRONMENT} yet. Runs execute the promoted version, never the draft on the canvas. Use Promote to make a saved version live in ${RUN_ENVIRONMENT} first.`,
    };
  }
  return { canRun: true, versionNumber: env.versionNumber };
}

/** The run lifecycle's final states (atlas section 03): nothing more happens after these. */
const FINAL_STATUSES: readonly string[] = ['Completed', 'Failed', 'Cancelled'];

/** True when `status` is a final run state: polling stops and Cancel no longer applies. */
export function isFinalStatus(status: string): boolean {
  return FINAL_STATUSES.includes(status);
}

/**
 * Cancel is offered only on a run that has not ended and has no cancel already on the way (asking
 * twice is pointless; the Gateway would treat it as a no-op).
 */
export function canCancelRun(status: string, cancellationRequested: boolean): boolean {
  return !isFinalStatus(status) && !cancellationRequested;
}

/** Run again is offered only once the run has ended; it starts a NEW run and never edits this one. */
export function canRerunRun(status: string): boolean {
  return isFinalStatus(status);
}
