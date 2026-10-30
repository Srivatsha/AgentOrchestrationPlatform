/**
 * File: HttpApprovalClient.ts
 * The real `IApprovalClient` implementation. `resolve` always calls the real, existing
 * `POST /api/v1/approvals/{taskId}/resolve` route -- it is never mocked, even in mock mode --
 * because this chunk's instructions are explicit that a failed real call must surface as an
 * error state, never silently fall back to mock data. Today that route is DI-wired to
 * `UnavailableApprovalTaskService` in the gateway, so every real call genuinely 503s; that is
 * the honest, correct behavior for this client to exhibit, not a bug in this file. `listPendingTasks`
 * calls the real contract's assumed URL and IS covered by the mock layer, since the gateway has
 * no list-pending-approvals endpoint at all yet (see `.claude/build-status.md`'s
 * `build-console-ui` row and its 2026-10-01 Escalation log entry).
 */
import { apiFetch } from './httpClient';
import { ApiError } from './errors';
import type { ApprovalDecision, ApprovalTask } from './types';
import type { IApprovalClient } from './IApprovalClient';

/** Wire shape for one item in the (not-yet-real) pending-approvals list response. */
interface ApprovalTaskHttpResponse {
  taskId: string;
  runId: string;
  assignee: string;
  reason: string;
  createdAt: string;
  slaDueAt: string | null;
  status: 'Pending' | 'Resolved';
}

/** HTTP-backed `IApprovalClient`, calling the real gateway (proxied in dev). */
export class HttpApprovalClient implements IApprovalClient {
  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. Call the real `GET /api/v1/approvals?assignee={assignee}` (ApprovalsController.ListPending,
   *    corrected 2026-10-30 -- no longer MSW-mocked). The server does not yet filter on
   *    `assignee` itself (see that controller's own doc comment); every pending task in the
   *    tenant comes back.
   * 2. Parse ISO date strings into `Date` objects for `createdAt`/`slaDueAt`.
   */
  async listPendingTasks(assignee: string): Promise<ApprovalTask[]> {
    const params = new URLSearchParams({ assignee });
    const tasks = await apiFetch<ApprovalTaskHttpResponse[]>(`/api/v1/approvals?${params.toString()}`);
    return tasks.map((t) => ({
      taskId: t.taskId,
      runId: t.runId,
      assignee: t.assignee,
      reason: t.reason,
      createdAt: new Date(t.createdAt),
      slaDueAt: t.slaDueAt ? new Date(t.slaDueAt) : null,
      status: t.status,
    }));
  }

  /** @inheritdoc */
  async resolve(taskId: string, decision: ApprovalDecision, comment?: string): Promise<void> {
    if (decision === 'rejected' && !comment?.trim()) {
      throw new ApiError('A comment is required when rejecting an approval.', null, 'validation');
    }

    await apiFetch<void>(`/api/v1/approvals/${encodeURIComponent(taskId)}/resolve`, {
      method: 'POST',
      body: { decision, comment: comment ?? null },
      // Derived from taskId alone (not taskId+decision): a double-click resolving the SAME task
      // twice, even with different in-flight decisions, must collide on the same idempotency key
      // so the second request is recognized as a retry of "resolve this task," not a new action.
      idempotencyKey: `resolve-${taskId}`,
    });
  }
}
