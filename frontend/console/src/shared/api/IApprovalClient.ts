/**
 * File: IApprovalClient.ts
 * The contract from component-technical-specification.md §1 (`listPendingTasks` and `resolve`,
 * unchanged), extended additively with the resolved history and one task's decision context (§22/§23). Split out from
 * `IWorkflowRunReadClient` (ISP) because a run-detail-only view has no business importing
 * approval-resolution capability.
 */
import type { ApprovalDecision, ApprovalTask, ApprovalTaskDetail, Paged } from './types';

/** Which pending list to read: the caller's own tasks, or the whole team's. */
export type ApprovalScope = 'mine' | 'team';

/** Contract for resolving Human-in-the-Loop tasks raised by a paused run. */
export interface IApprovalClient {
  /**
   * Lists approval tasks currently pending for a given assignee.
   * @param assignee The resolver identity (user id) to list tasks for.
   * @returns The assignee's currently pending tasks.
   */
  listPendingTasks(assignee: string): Promise<ApprovalTask[]>;

  /**
   * Lists ONE page of the pending tasks the caller may resolve (the server pages the list; nothing else is loaded).
   * @param page The 1-based page.
   * @param pageSize Rows per page (25, 50 or 100).
   * @param scope `mine` (default: what the caller may resolve) or `team` (pending tasks of every workflow in projects the caller can reach, plus the caller's own; the server allows it only for pending).
   * @returns The page's tasks and the total the caller may see.
   */
  listPendingTasksPage(page: number, pageSize: number, scope?: ApprovalScope): Promise<Paged<ApprovalTask>>;

  /**
   * Resolves a pending approval, which raises the external event the paused Durable Task
   * Framework orchestration is waiting on.
   * @param taskId The approval task to resolve.
   * @param decision `"approved"` or `"rejected"`.
   * @param comment Required by the server when `decision` is `"rejected"`.
   * @remarks
   * Steps:
   * 1. Validate a decision comment is present when `decision === "rejected"`.
   * 2. `POST /api/v1/approvals/{taskId}/resolve` with an idempotency key derived from `taskId`
   *    so a double-click (or a second browser tab racing the first) can't resolve twice.
   * 3. On 409 (already resolved), throw an `ApiError` of kind `"already-resolved"` so the caller
   *    can surface "already handled" rather than a generic error -- this is an expected race,
   *    not a failure.
   */
  resolve(taskId: string, decision: ApprovalDecision, comment?: string): Promise<void>;

  /**
   * Lists tasks already closed, newest first: decided, or closed because their run was cancelled.
   * @param limit Most rows to return (the Gateway allows 1 to 200; default 50).
   * @returns The closed tasks, each with decision, resolver, comment and time.
   */
  listResolvedTasks(limit?: number): Promise<ApprovalTask[]>;

  /**
   * Lists ONE page of closed tasks, newest first (the server pages the list; nothing else is loaded).
   * @param page The 1-based page.
   * @param pageSize Rows per page (25, 50 or 100).
   * @returns The page's tasks and the total the caller may see.
   */
  listResolvedTasksPage(page: number, pageSize: number): Promise<Paged<ApprovalTask>>;

  /**
   * Reads one task with the context a decision needs.
   * @param taskId The task to read.
   * @returns The task, the run's input, the preceding node's output and whether either was shortened.
   * @throws ApiError of kind `not-found` when the task does not exist for the caller.
   */
  getTask(taskId: string): Promise<ApprovalTaskDetail>;
}
