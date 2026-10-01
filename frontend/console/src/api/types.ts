/**
 * File: types.ts
 * UI-facing view models for run and approval data, plus the wire-level DTOs the real gateway
 * actually returns. Kept in one file (rather than split across a "wire" and "view model" file
 * per entity) because every mapping function in this client layer needs both shapes side by
 * side to do its job, and the gateway's wire shapes are small enough that splitting them out
 * would add indirection without adding clarity.
 */

/**
 * The run's lifecycle status. Mirrors `ref.RunStatusCodes` exactly (the same eight values the
 * real `AgentPlatform.WebApiGateway.Domain.Enums.RunStatus` enum holds) and the run-state
 * machine in `platform-flow-atlas.html` ("Run lifecycle - the state machine around the graph") --
 * this UI must never invent a ninth status or rename one of these eight.
 */
export type RunStatus =
  | 'Queued'
  | 'Dispatched'
  | 'Running'
  | 'Paused'
  | 'Retrying'
  | 'Completed'
  | 'Failed'
  | 'Cancelled';

/** The two states a `hitl.ApprovalTasks` row can be in, mirroring `ref.ApprovalStatusCodes`. */
export type ApprovalTaskStatus = 'Pending' | 'Resolved';

/** The decision a resolver records against a pending approval task. */
export type ApprovalDecision = 'approved' | 'rejected';

/**
 * Wire shape for `GET /api/v1/runs/{runId}`, matching the real gateway's
 * `RunSummaryHttpResponse` record field-for-field (see
 * `src/AgentPlatform.WebApiGateway.Api/Contracts/RunContracts.cs`).
 */
export interface RunSummaryHttpResponse {
  runId: string;
  status: string;
  workflowVersionId: string;
  startedAt: string | null;
  completedAt: string | null;
  outputPayloadJson: string | null;
}

/** The UI's run summary view model: wire strings parsed into `Date`s and a typed status. */
export interface RunSummary {
  runId: string;
  status: RunStatus;
  workflowVersionId: string;
  startedAt: Date | null;
  completedAt: Date | null;
  outputPayloadJson: string | null;
}

/** A cursor-paged page of run summaries, as returned by `listRuns`. */
export interface RunSummaryPage {
  items: RunSummary[];
  nextCursor: string | null;
}

/**
 * One entry in a run's execution timeline. Today this is synthesized from the fields
 * `RunSummaryHttpResponse` actually carries (started/current-status/completed) because the real
 * gateway does not yet expose per-node DTF history -- see `getRunDetail`'s own doc comment.
 * Once `build-agent-runner-executor` exposes that history, this shape is where each real
 * node-execution event will slot in without changing any component that renders it.
 */
export interface RunTimelineEntry {
  id: string;
  label: string;
  timestamp: Date | null;
  status: RunStatus;
  /** Whether this point in the timeline has definitely happened, is happening now, or is a
   * projected future step the UI has not confirmed yet. */
  phase: 'complete' | 'current' | 'pending';
}

/** Full detail for one run: the summary plus its (currently summary-derived) timeline. */
export interface RunDetail extends RunSummary {
  timeline: RunTimelineEntry[];
}

/**
 * A pending (or just-resolved) human-in-the-loop approval task, as surfaced in the task inbox.
 * `slaDueAt` is what lets the UI show "waiting on Jordan, due in 3h" instead of a bare spinner.
 */
export interface ApprovalTask {
  taskId: string;
  runId: string;
  assignee: string;
  /** Why the run is paused on this task -- e.g. the node's display name. */
  reason: string;
  createdAt: Date;
  slaDueAt: Date | null;
  status: ApprovalTaskStatus;
}

/** Request body for `POST /api/v1/dev-auth/token`, matching `DevTokenHttpRequest` exactly. */
export interface DevTokenRequest {
  userId: string;
  tenantId: string;
  role: 'Operator' | 'Viewer' | 'Approver' | 'Admin';
}

/** Response body for `POST /api/v1/dev-auth/token`, matching `DevTokenHttpResponse` exactly. */
export interface DevTokenResponse {
  accessToken: string;
  expiresAtUtc: string;
}
