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

/** The states an approval task can be in: open, decided, or closed together with its cancelled run. */
export type ApprovalTaskStatus = 'Pending' | 'Resolved' | 'Cancelled';

/**
 * One server page of a list and the total across all pages (build-console-pagination). The `list...Page` client methods
 * return it: they request exactly one page from the Gateway and never load the rest.
 */
export interface Paged<T> {
  /** The rows of the requested page. */
  items: T[];
  /** Rows across all pages, counted by the server after its filters and access rules. */
  totalCount: number;
}

/** The decision a resolver records against a pending approval task. */
export type ApprovalDecision = 'approved' | 'rejected';

/**
 * Wire shape for `GET /api/v1/runs/{runId}` and one item of `GET /api/v1/runs`, matching the real
 * gateway's `RunSummaryHttpResponse` record field-for-field (see
 * `src/WebApiGateway/AgentPlatform.WebApiGateway.Api/Contracts/RunContracts.cs`). Every field after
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
  /** True (with a null output) when the output could not be masked safely. Missing means false. */
  outputWithheld?: boolean;
  /** True (with a null input) when the input could not be shown safely. Missing means false. */
  inputWithheld?: boolean;
  /** For a Failed run that stopped on a step: that step's id, name and its own failure message. Missing otherwise. */
  failedStepId?: string | null;
  failedStepName?: string | null;
  failureReason?: string | null;
  /** Who or what started the run. Missing on an older gateway. */
  startedBy?: RunStartedBy | null;
  /** Detail only: the machine, runner and account that ran it. Missing or null for older runs. */
  ranOn?: RunHost | null;
  /** Detail only: present only when a different runner picked the run up after a pause. */
  resumedOn?: RunResumedHost | null;
}

/** The kinds of origin a run can have, as the Gateway reports them (also the list filter's values). */
export type RunStartedByKind = 'Person' | 'Queue' | 'Email' | 'Schedule' | 'Webhook';

/** Who or what started a run. `label` is the final display text (a person's rerun already ends with " · Run again"). */
export interface RunStartedBy {
  kind: RunStartedByKind;
  label: string;
  isRerun: boolean;
}

/** The machine, runner and account a run executed on. */
export interface RunHost {
  machineName: string;
  runnerId: string;
  runAs: string;
}

/** The host a run resumed on, and what it had been waiting for. */
export interface RunResumedHost extends RunHost {
  after: 'approval' | 'timer';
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
  /** The run output was withheld because it could not be masked safely. */
  outputWithheld: boolean;
  /** The run input was withheld because it could not be shown safely. */
  inputWithheld: boolean;
  /** The step a Failed run stopped on, and why; null when the run did not stop on a step. */
  failedStepId: string | null;
  failedStepName: string | null;
  failureReason: string | null;
  /** Who or what started the run; null when the server did not say (older gateway). */
  startedBy: RunStartedBy | null;
  /** Where the run executed; null for older runs and in the list. */
  ranOn: RunHost | null;
  /** Where the run resumed, only when that differs from where it started. */
  resumedOn: RunResumedHost | null;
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
  /** Origin filter; absent = Anyone. */
  startedByKind?: RunStartedByKind | null;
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

/** Optional narrowing of an approvals list (the summary cards open the lists with it). */
export interface ApprovalListFilter {
  /** Only tasks of this project (the server answers 404 for a project the caller cannot reach). */
  projectId?: string | null;
  /** Pending lists: only overdue tasks, or only those due in the next 24 hours. */
  sla?: 'overdue' | 'due24h';
  /** Completed list: only tasks decided at or after this instant (ISO 8601, UTC). */
  since?: string;
}

/** The numbers behind the Approvals summary cards and tab badges (`GET /api/v1/approvals/summary`), for one project or all projects. */
export interface ApprovalSummary {
  /** Pending tasks the caller can decide (the Inbox list total). */
  inbox: number;
  /** Pending tasks in the Team list total. */
  team: number;
  /** Project link requests the caller could decide (own requests left out). */
  links: number;
  /** Inbox plus links. */
  total: number;
  /** Inbox tasks past their SLA. */
  overdue: number;
  /** Inbox tasks within SLA and due in the next 24 hours. */
  dueSoon: number;
  /** Tasks decided since the start of the week that the caller may see. */
  completedCount: number;
  /** Mean seconds from request to decision for those, or null when there are none. */
  averageDecisionSeconds: number | null;
}

/** How many items wait for the signed-in user on each approvals tab (`GET /api/v1/approvals/counts`). */
export interface ApprovalCounts {
  /** Pending approval tasks the caller can decide (the Inbox list total). */
  inbox: number;
  /** Pending tasks in the Team list total (includes ones the caller can only read). */
  team: number;
  /** Project link requests the caller could decide (their own requests are left out; zero without connectors.publish). */
  links: number;
  /** What the left-menu badge shows: inbox plus links, the two things the caller can act on. */
  total: number;
}

/**
 * A human-in-the-loop approval task as the inbox shows it, mapped from the Gateway's
 * `ApprovalTaskHttpResponse`. `slaDueAt` is what lets the UI show "waiting on Jordan, due in 3h"
 * instead of a bare spinner; the `resolved*`/`decision`/`comment` fields are set only once the task
 * is closed.
 */
export interface ApprovalTask {
  taskId: string;
  runId: string;
  /** The approval node's id in the workflow graph. */
  nodeId: string;
  /** The node's display name, or its id when the graph gives it none. */
  nodeName: string;
  /** Whether `assignee` is a role name or one person. */
  assigneeKind: 'role' | 'user';
  /** The real assignee: the role name, or the user's display name. */
  assignee: string;
  status: ApprovalTaskStatus;
  createdAt: Date;
  slaDueAt: Date;
  /** True when the task is still pending past its SLA deadline. */
  slaBreached: boolean;
  workflowId: string | null;
  workflowName: string | null;
  workflowVersionNumber: number | null;
  /** The workflow's project; absent or null when it has none or the caller cannot reach it. */
  projectId?: string | null;
  projectName?: string | null;
  resolvedBy: string | null;
  resolvedByName: string | null;
  /** "Approved" or "Rejected" once decided; null while pending or when closed by cancellation. */
  decision: string | null;
  comment: string | null;
  resolvedAt: Date | null;
}

/**
 * One task plus what a person needs to decide: the run's input and what the node before the approval
 * produced, exactly as the Gateway returns them (shortened to its display limit). Never an asset value.
 */
export interface ApprovalTaskDetail {
  task: ApprovalTask;
  runInputJson: string | null;
  precedingOutputJson: string | null;
  /** True when either value was shortened by the Gateway. */
  truncated: boolean;
}

/**
 * Request body for `POST /api/v1/dev-auth/token`: identity only. What the user may do comes from
 * their database personas, never from the token.
 */
export interface DevTokenRequest {
  userId: string;
  tenantId: string;
}

/** Request body for `POST /api/v1/dev-auth/switch-tenant`: the tenant to move to (membership is checked server-side). */
export interface SwitchTenantRequest {
  tenantId: string;
}

/** One tenant a dev sign-in user belongs to, from `GET /api/v1/dev-auth/users`. */
export interface DevUserTenant {
  tenantId: string;
  tenantName: string;
}

/** One selectable dev sign-in user, from `GET /api/v1/dev-auth/users`. */
export interface DevUser {
  userId: string;
  displayName: string;
  email: string;
  tenants: DevUserTenant[];
}

/** One of the caller's tenant memberships, from `GET /api/v1/session/tenants`. */
export interface TenantMembership {
  tenantId: string;
  tenantName: string;
  /** The caller's persona names in that tenant. */
  personas: string[];
  /** True for the tenant the current token acts in. */
  isCurrent: boolean;
}

/** Response body for `POST /api/v1/dev-auth/token`, matching `DevTokenHttpResponse` exactly. */
export interface DevTokenResponse {
  accessToken: string;
  expiresAtUtc: string;
}
