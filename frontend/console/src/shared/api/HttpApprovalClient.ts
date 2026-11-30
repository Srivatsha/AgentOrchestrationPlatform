/**
 * File: HttpApprovalClient.ts
 * The real `IApprovalClient`, calling the Gateway's `ApprovalsController`:
 * `GET /api/v1/approvals?state=pending|resolved&limit=`, `GET /api/v1/approvals/{taskId}` and
 * `POST /api/v1/approvals/{taskId}/resolve`. It reads the Gateway's real `ApprovalTaskHttpResponse`
 * (node name, real assignee, workflow name and version, resolver, decision, comment) and maps it to
 * the Console's `ApprovalTask`. A failed call is thrown as an `ApiError` and never replaced with
 * mock data. Access (the approval-resolve permission) is decided by the server; this client only reports it.
 */
import { apiFetch, fetchAllPages, fetchPage } from './httpClient';
import { ApiError } from './errors';
import type { ApprovalCounts, ApprovalListFilter, ApprovalSummary, ApprovalDecision, ApprovalTask, ApprovalTaskDetail, ApprovalTaskStatus, Paged } from './types';
import type { ApprovalScope, IApprovalClient } from './IApprovalClient';

/** Wire shape of one task: the Gateway's `ApprovalTaskHttpResponse`. */
export interface ApprovalTaskHttpResponse {
  taskId: string;
  runId: string;
  nodeId: string;
  nodeName: string;
  assigneeKind: string;
  assignee: string;
  status: string;
  createdAt: string;
  slaDueAt: string;
  slaBreached: boolean;
  workflowId: string | null;
  workflowName: string | null;
  workflowVersionNumber: number | null;
  projectId?: string | null;
  projectName?: string | null;
  resolvedBy: string | null;
  resolvedByName: string | null;
  decision: string | null;
  comment: string | null;
  resolvedAt: string | null;
}

/**
 * Builds the optional filter part of a list URL.
 * @param filter The narrowing, or undefined.
 * @returns `&projectId=..&sla=..&since=..` for the members set, or an empty string.
 */
function filterQuery(filter?: ApprovalListFilter): string {
  if (!filter) return '';
  let q = '';
  if (filter.projectId) q += `&projectId=${encodeURIComponent(filter.projectId)}`;
  if (filter.sla) q += `&sla=${filter.sla}`;
  if (filter.since) q += `&since=${encodeURIComponent(filter.since)}`;
  return q;
}

/** Wire shape of `GET /api/v1/approvals/{taskId}`: the Gateway's `ApprovalTaskDetailHttpResponse`. */
interface ApprovalTaskDetailHttpResponse {
  task: ApprovalTaskHttpResponse;
  runInputJson: string | null;
  precedingOutputJson: string | null;
  truncated: boolean;
}

/**
 * One idempotency scope per page load. The key must collide for a double-click in this tab, but not
 * for another person's (or another tab's) attempt on the same task: if it did, the Gateway would
 * replay this tab's cached 204 to the second resolver instead of telling them "already handled".
 */
const ATTEMPT_SCOPE: string = globalThis.crypto?.randomUUID?.() ?? `${Date.now()}-${Math.random()}`;

/**
 * Maps one wire task to the Console model.
 * @param t The Gateway's task row.
 * @returns The task with real `Date`s and narrowed kind and status.
 * @remarks
 * Steps:
 * 1. Parse the ISO strings into `Date`s (`resolvedAt` stays null while the task is open).
 * 2. Narrow `assigneeKind` to "user" or "role" and pass `status` through for the badge registry.
 */
export function mapApprovalTask(t: ApprovalTaskHttpResponse): ApprovalTask {
  return {
    taskId: t.taskId,
    runId: t.runId,
    nodeId: t.nodeId,
    nodeName: t.nodeName,
    assigneeKind: t.assigneeKind === 'user' ? 'user' : 'role',
    assignee: t.assignee,
    status: t.status as ApprovalTaskStatus,
    createdAt: new Date(t.createdAt),
    slaDueAt: new Date(t.slaDueAt),
    slaBreached: t.slaBreached,
    workflowId: t.workflowId,
    workflowName: t.workflowName,
    projectId: t.projectId ?? null,
    projectName: t.projectName ?? null,
    workflowVersionNumber: t.workflowVersionNumber,
    resolvedBy: t.resolvedBy,
    resolvedByName: t.resolvedByName,
    decision: t.decision,
    comment: t.comment,
    resolvedAt: t.resolvedAt ? new Date(t.resolvedAt) : null,
  };
}

/** HTTP-backed `IApprovalClient`, calling the real gateway (proxied in dev). */
export class HttpApprovalClient implements IApprovalClient {
  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Call `GET /api/v1/approvals?state=pending`. The Gateway decides which tasks the caller may
   *    see and ignores any assignee filter, so `assignee` is deliberately not sent.
   * 2. Map each row with `mapApprovalTask`.
   */
  async listPendingTasks(assignee: string): Promise<ApprovalTask[]> {
    void assignee; // The server scopes the list to the caller; the parameter exists for spec section 1's signature.
    const rows = await fetchAllPages<ApprovalTaskHttpResponse>('/api/v1/approvals?state=pending');
    return rows.map(mapApprovalTask);
  }

  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Call `GET /api/v1/approvals?state=resolved&limit=N` (decided, or closed with a cancelled run).
   * 2. Map each row with `mapApprovalTask`.
   */
  async listResolvedTasks(limit = 50): Promise<ApprovalTask[]> {
    const rows = await fetchAllPages<ApprovalTaskHttpResponse>('/api/v1/approvals?state=resolved', limit);
    return rows.map(mapApprovalTask);
  }

  /**
   * @inheritdoc
   * @remarks Steps: GET one page of `/api/v1/approvals?state=pending` (adding `&scope=team` for the team list, and `projectId` and `sla` when filtered) and map its rows.
   */
  async listPendingTasksPage(page: number, pageSize: number, scope: ApprovalScope = 'mine', filter?: ApprovalListFilter): Promise<Paged<ApprovalTask>> {
    const path = (scope === 'team' ? '/api/v1/approvals?state=pending&scope=team' : '/api/v1/approvals?state=pending') + filterQuery(filter);
    const result = await fetchPage<ApprovalTaskHttpResponse>(path, page, pageSize);
    return { items: result.items.map(mapApprovalTask), totalCount: result.totalCount };
  }

  /**
   * @inheritdoc
   * @remarks Steps: GET one page of `/api/v1/approvals?state=resolved` (adding `projectId` and `since` when filtered) and map its rows.
   */
  async listResolvedTasksPage(page: number, pageSize: number, filter?: ApprovalListFilter): Promise<Paged<ApprovalTask>> {
    const result = await fetchPage<ApprovalTaskHttpResponse>('/api/v1/approvals?state=resolved' + filterQuery(filter), page, pageSize);
    return { items: result.items.map(mapApprovalTask), totalCount: result.totalCount };
  }

  /**
   * @inheritdoc
   * @remarks Steps: GET `/api/v1/approvals/summary?since=<UTC instant>` (adding `&projectId=` for one project) and return it as the server sent it.
   */
  async getSummary(projectId: string | null, since: Date): Promise<ApprovalSummary> {
    const query = `since=${encodeURIComponent(since.toISOString())}${projectId ? `&projectId=${encodeURIComponent(projectId)}` : ''}`;
    return apiFetch<ApprovalSummary>(`/api/v1/approvals/summary?${query}`);
  }

  /**
   * @inheritdoc
   * @remarks Steps: GET `/api/v1/approvals/counts` and return its four numbers (inbox, team, links, total) as they are.
   */
  async getCounts(): Promise<ApprovalCounts> {
    const c = await apiFetch<ApprovalCounts>('/api/v1/approvals/counts');
    return { inbox: c.inbox, team: c.team, links: c.links, total: c.total };
  }

  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Call `GET /api/v1/approvals/{taskId}` (a 404 becomes an `ApiError` of kind `not-found`).
   * 2. Map the task and pass the run input, preceding output and `truncated` through unchanged.
   */
  async getTask(taskId: string): Promise<ApprovalTaskDetail> {
    const d = await apiFetch<ApprovalTaskDetailHttpResponse>(`/api/v1/approvals/${encodeURIComponent(taskId)}`);
    return {
      task: mapApprovalTask(d.task),
      runInputJson: d.runInputJson,
      precedingOutputJson: d.precedingOutputJson,
      truncated: d.truncated,
    };
  }

  /** @inheritdoc */
  async resolve(taskId: string, decision: ApprovalDecision, comment?: string): Promise<void> {
    if (decision === 'rejected' && !comment?.trim()) {
      throw new ApiError('A comment is required when rejecting an approval.', null, 'validation');
    }

    await apiFetch<void>(`/api/v1/approvals/${encodeURIComponent(taskId)}/resolve`, {
      method: 'POST',
      body: { decision, comment: comment ?? null },
      // Scoped to the task and this page load (see ATTEMPT_SCOPE): a double-click here collides and
      // is treated as one action, while a second person's attempt reaches the server and gets 409.
      idempotencyKey: `resolve-${taskId}-${ATTEMPT_SCOPE}`,
    });
  }
}
