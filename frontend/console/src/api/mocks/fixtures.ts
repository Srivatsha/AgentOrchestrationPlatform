/**
 * File: fixtures.ts
 * Fixture data for the pending-approvals list (`GET /api/v1/approvals`), the one mocked route the
 * approval inbox still reads in mock mode. The run list used to be mocked here too; it is a real
 * Gateway route now (and the run pages are built on the real list/detail/timeline), so its fixtures
 * were removed rather than left to drift from the real shape. Deliberately separate from
 * `handlers.ts` so the data shape stays readable without the MSW plumbing around it.
 * NOTE: the approval fixture lines below still use the `dev-approver` assignee because they belong
 * to `build-approval-inbox-ui` (ApprovalInboxPage and its tests share them); that chunk removes them.
 */
import type { ApprovalTask } from '../types';

/** Builds the mock pending-approvals fixture for the task inbox. */
export function buildMockApprovalTasks(): ApprovalTask[] {
  const now = Date.now();
  return [
    {
      taskId: 'bbbbbbbb-0000-0000-0000-000000000001',
      runId: 'aaaaaaaa-0000-0000-0000-000000000002',
      assignee: 'dev-approver',
      reason: 'Approve mainframe write-back for claim #48213',
      createdAt: new Date(now - 40 * 60_000),
      slaDueAt: new Date(now + 2 * 3_600_000),
      status: 'Pending',
    },
    {
      taskId: 'bbbbbbbb-0000-0000-0000-000000000002',
      runId: '0f420654-ddab-4ae9-b7af-233099a94048',
      assignee: 'dev-approver',
      reason: 'Approve data-validation override',
      createdAt: new Date(now - 5 * 3_600_000),
      slaDueAt: new Date(now - 30 * 60_000), // overdue, on purpose, to prove the "overdue" state renders
      status: 'Pending',
    },
  ];
}
