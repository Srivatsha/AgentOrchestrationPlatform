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
 * Wire shape for `GET /api/v1/runs/{runId}` and one item of `GET /api/v1/runs`, matching the real
 * gateway's `RunSummaryHttpResponse` record field-for-field (see
 * `src/AgentPlatform.WebApiGateway.Api/Contracts/RunContracts.cs`). Every field after
 * `outputPayloadJson` is optional on the wire (a run whose workflow was removed, or an older
 * gateway, may omit it), so the mapper supplies a null/false default.
 */
export interface RunSummaryHttpResponse {
  runId: string;
  status: string;
  workflowVersionId: string;
  startedAt: string | null;
  completedAt: string | null;
  outputPayloadJson: string | null;
  workflowId?: string | null;
  workflowName?: string | null;
  workflowVersionNumber?: number | null;
  projectId?: string | null;
  projectName?: string | null;
  trigger?: string | null;
  rerunOfRunId?: string | null;
  cancellationRequested?: boolean;
  cancellationRequestedAt?: string | null;
  inputPayloadJson?: string | null;
  workflowDeleted?: boolean;
}

/** The UI's run summary view model: wire strings parsed into `Date`s and a typed status. */
export interface RunSummary {
  runId: string;
  status: RunStatus;
  workflowVersionId: string;
  startedAt: Date | null;
  completedAt: Date | null;
  outputPayloadJson: string | null;
  workflowId: string | null;
  workflowName: string | null;
  workflowVersionNumber: number | null;
  projectId: string | null;
  projectName: string | null;
  /** How the run began (e.g. "Manual", "Schedule"), as the Gateway recorded it. */
  trigger: string | null;
  /** The run this one re-ran, when it was started with "Run again". */
  rerunOfRunId: string | null;
  /** A cancel was asked for and the run has not ended yet. A fact about the run, never a status. */
  cancellationRequested: boolean;
  cancellationRequestedAt: Date | null;
  inputPayloadJson: string | null;
  workflowDeleted: boolean;
}

/**
 * Server-side filters for the run list. Every field is optional; an absent field means "no
 * filter" (so no `projectId` is the explicit "All projects"). `from`/`to` are `YYYY-MM-DD` or ISO
 * instants, passed through to the Gateway untouched.
 */
export interface RunListFilter {
  projectId?: string | null;
  status?: RunStatus | null;
  workflowId?: string | null;
  from?: string | null;
  to?: string | null;
}

/** A cursor-paged page of run summaries, as returned by `listRuns`. */
export interface RunSummaryPage {
  items: RunSummary[];
  nextCursor: string | null;
}

/**
 * Full detail for one run. The per-node timeline is NOT part of this: it comes from
 * Studio's shared `RunTimelineDto` (`GET /api/v1/runs/{id}/timeline`), so Console has one
 * timeline model, not two.
 */
export type RunDetail = RunSummary;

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
