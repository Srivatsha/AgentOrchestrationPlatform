/**
 * File: mapping.ts
 * Wire-DTO -> view-model mapping shared by both real client implementations. Pulled out of the
 * clients themselves so `HttpWorkflowRunReadClient` stays focused on the two methods its
 * interface declares, not on parsing details.
 */
import { ApiError } from './errors';
import type { RunStatus, RunSummary, RunSummaryHttpResponse, RunTimelineEntry } from './types';

/** The closed set of statuses the gateway is allowed to report, mirroring `ref.RunStatusCodes`. */
const KNOWN_RUN_STATUSES: readonly RunStatus[] = [
  'Queued',
  'Dispatched',
  'Running',
  'Paused',
  'Retrying',
  'Completed',
  'Failed',
  'Cancelled',
];

/**
 * Validates a raw status string against the closed `RunStatus` union.
 * @param raw The `status` field from `RunSummaryHttpResponse`.
 * @returns The same value, narrowed to `RunStatus`.
 * @throws {ApiError} If the server reports a status this UI does not know about -- a real
 * schema/contract drift, surfaced as an error rather than silently rendered as a blank badge.
 */
export function parseRunStatus(raw: string): RunStatus {
  if ((KNOWN_RUN_STATUSES as readonly string[]).includes(raw)) {
    return raw as RunStatus;
  }
  throw new ApiError(`Unknown run status "${raw}" reported by the server.`, null, 'unknown');
}

/**
 * Maps the wire-level `RunSummaryHttpResponse` into the UI's `RunSummary` view model.
 * @param dto The response body from `GET /api/v1/runs/{runId}` (or one page item from
 * `GET /api/v1/runs`).
 * @returns The equivalent view model, with ISO date strings parsed to `Date` objects.
 */
export function toRunSummary(dto: RunSummaryHttpResponse): RunSummary {
  return {
    runId: dto.runId,
    status: parseRunStatus(dto.status),
    workflowVersionId: dto.workflowVersionId,
    startedAt: dto.startedAt ? new Date(dto.startedAt) : null,
    completedAt: dto.completedAt ? new Date(dto.completedAt) : null,
    outputPayloadJson: dto.outputPayloadJson,
  };
}

/** Terminal statuses that end a run's execution. */
const TERMINAL_STATUSES: readonly RunStatus[] = ['Completed', 'Failed', 'Cancelled'];

/**
 * Synthesizes a best-effort timeline from the fields a `RunSummary` actually carries.
 * @param summary The run summary to derive a timeline from.
 * @returns An honest, summary-derived timeline -- never fabricated per-node execution events.
 * @remarks
 * Steps:
 * 1. Always include a "Started" entry if `startedAt` is set.
 * 2. If the run has not reached a terminal status, add a "current" entry for its live status
 *    (e.g. "Running", "Paused - awaiting approval", "Retrying").
 * 3. If the run has reached a terminal status, add that terminal status as the final, completed
 *    entry at `completedAt`.
 * This is deliberately coarse: it is NOT the per-node Durable Task Framework history the full
 * `RunDetail.timeline` contract implies. That history isn't exposed by the gateway yet (see
 * `.claude/build-status.md`'s `build-console-ui` row and its 2026-10-01 Escalation log entry)
 * -- `build-agent-runner-executor` is where it will come from.
 * This function is the one place that expands once that data exists, without any component
 * needing to change.
 */
export function buildTimelineFromSummary(summary: RunSummary): RunTimelineEntry[] {
  const entries: RunTimelineEntry[] = [];

  if (summary.startedAt) {
    entries.push({
      id: 'started',
      label: 'Run started',
      timestamp: summary.startedAt,
      status: 'Running',
      phase: 'complete',
    });
  } else {
    entries.push({ id: 'queued', label: 'Queued', timestamp: null, status: 'Queued', phase: 'complete' });
  }

  const isTerminal = TERMINAL_STATUSES.includes(summary.status);
  if (!isTerminal) {
    entries.push({
      id: 'current',
      label: currentStatusLabel(summary.status),
      timestamp: null,
      status: summary.status,
      phase: 'current',
    });
  } else {
    entries.push({
      id: 'terminal',
      label: summary.status,
      timestamp: summary.completedAt,
      status: summary.status,
      phase: 'complete',
    });
  }

  return entries;
}

/** Human-readable label for a run's current (non-terminal) status, used in the timeline. */
function currentStatusLabel(status: RunStatus): string {
  switch (status) {
    case 'Paused':
      return 'Paused - awaiting approval';
    case 'Retrying':
      return 'Retrying after a transient error';
    default:
      return status;
  }
}
