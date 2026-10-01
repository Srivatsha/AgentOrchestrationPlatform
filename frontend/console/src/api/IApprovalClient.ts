/**
 * File: IApprovalClient.ts
 * The fixed contract from component-technical-specification.md §1, verbatim. Split out from
 * `IWorkflowRunReadClient` (ISP) because a run-detail-only view has no business importing
 * approval-resolution capability.
 */
import type { ApprovalDecision, ApprovalTask } from './types';

/** Contract for resolving Human-in-the-Loop tasks raised by a paused run. */
export interface IApprovalClient {
  /**
   * Lists approval tasks currently pending for a given assignee.
   * @param assignee The resolver identity (user id) to list tasks for.
   * @returns The assignee's currently pending tasks.
   */
  listPendingTasks(assignee: string): Promise<ApprovalTask[]>;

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
}
