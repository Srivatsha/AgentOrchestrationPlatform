/**
 * File: approvalFixtures.ts
 * Builders for approval test data in the Gateway's real shape (node name, real assignee, workflow name
 * and version, SLA), used by the approval component and hook tests. Test-only; not a dev mock layer.
 */
import type { ApprovalTask, ApprovalTaskDetail } from '@/shared/api/types';

/**
 * Builds a pending approval task, overriding any field.
 * @param overrides Fields to change from the defaults (a pending task for role Approver, due in 2h).
 * @returns A complete `ApprovalTask`.
 */
export function makeApprovalTask(overrides: Partial<ApprovalTask> = {}): ApprovalTask {
  const now = Date.now();
  return {
    taskId: 'task-1',
    runId: 'aaaaaaaa-0000-0000-0000-000000000002',
    nodeId: 'gate',
    nodeName: 'Manager sign-off',
    assigneeKind: 'role',
    assignee: 'Approver',
    status: 'Pending',
    createdAt: new Date(now - 40 * 60_000),
    slaDueAt: new Date(now + 2 * 3_600_000),
    slaBreached: false,
    workflowId: 'wf-1',
    workflowName: 'Claims intake',
    workflowVersionNumber: 3,
    resolvedBy: null,
    resolvedByName: null,
    decision: null,
    comment: null,
    resolvedAt: null,
    ...overrides,
  };
}

/**
 * Builds a task detail around a task.
 * @param task The task (defaults to a pending one).
 * @param overrides Detail fields to change (run input, preceding output, truncated).
 * @returns A complete `ApprovalTaskDetail`.
 */
export function makeApprovalDetail(task: ApprovalTask = makeApprovalTask(), overrides: Partial<ApprovalTaskDetail> = {}): ApprovalTaskDetail {
  return {
    task,
    runInputJson: '{"claimId":"C-48213"}',
    precedingOutputJson: '{"score":0.92}',
    truncated: false,
    ...overrides,
  };
}
