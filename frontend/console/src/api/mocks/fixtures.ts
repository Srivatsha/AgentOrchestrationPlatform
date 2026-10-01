/**
 * File: fixtures.ts
 * Fixture data for the two gateway capabilities that do not exist yet: the paged run list
 * (`GET /api/v1/runs`) and the pending-approvals list (`GET /api/v1/approvals`). Deliberately
 * separate from `handlers.ts` so the data shape stays readable without the MSW plumbing around
 * it. Every other view in this app (run detail, dev-auth) talks to the real gateway -- these two
 * fixtures exist solely because §1's contract calls for endpoints §3 never specified (logged in
 * `.claude/build-status.md`'s Escalation log).
 */
import type { ApprovalTask, RunSummary } from '../types';

const DEV_TENANT_RUN_IDS = [
  '0f420654-ddab-4ae9-b7af-233099a94048',
  '5a370a42-ae29-4b03-a6dd-38fd2c9ee892',
  '4f766553-2bf0-4305-834e-b10c7a67d864',
  '67555be5-6dc8-41fb-9101-5657124013a2',
];

/**
 * Builds the mock run-list fixture. The four run IDs above are real rows in
 * `AgentPlatformDev.execution.RunHistory` under the dev tenant (all currently `Running`) so that
 * clicking through from the mock list into the run-detail view lands on a real, provable run
 * rather than a dead end -- the rest of this fixture is fabricated to round the list out to a
 * believable page.
 */
export function buildMockRuns(): RunSummary[] {
  const now = Date.now();
  const realRunning: RunSummary[] = DEV_TENANT_RUN_IDS.map((runId, i) => ({
    runId,
    status: 'Running',
    workflowVersionId: '11111111-2222-3333-4444-555555555555',
    startedAt: new Date(now - (i + 1) * 15 * 60_000),
    completedAt: null,
    outputPayloadJson: null,
  }));

  const fabricated: RunSummary[] = [
    {
      runId: 'aaaaaaaa-0000-0000-0000-000000000001',
      status: 'Completed',
      workflowVersionId: '11111111-2222-3333-4444-555555555555',
      startedAt: new Date(now - 3 * 3_600_000),
      completedAt: new Date(now - 3 * 3_600_000 + 9 * 60_000),
      outputPayloadJson: '{"result":"ok"}',
    },
    {
      runId: 'aaaaaaaa-0000-0000-0000-000000000002',
      status: 'Paused',
      workflowVersionId: '11111111-2222-3333-4444-555555555555',
      startedAt: new Date(now - 45 * 60_000),
      completedAt: null,
      outputPayloadJson: null,
    },
    {
      runId: 'aaaaaaaa-0000-0000-0000-000000000003',
      status: 'Failed',
      workflowVersionId: '11111111-2222-3333-4444-555555555555',
      startedAt: new Date(now - 6 * 3_600_000),
      completedAt: new Date(now - 6 * 3_600_000 + 2 * 60_000),
      outputPayloadJson: null,
    },
    {
      runId: 'aaaaaaaa-0000-0000-0000-000000000004',
      status: 'Retrying',
      workflowVersionId: '11111111-2222-3333-4444-555555555555',
      startedAt: new Date(now - 20 * 60_000),
      completedAt: null,
      outputPayloadJson: null,
    },
    {
      runId: 'aaaaaaaa-0000-0000-0000-000000000005',
      status: 'Cancelled',
      workflowVersionId: '11111111-2222-3333-4444-555555555555',
      startedAt: new Date(now - 10 * 3_600_000),
      completedAt: new Date(now - 10 * 3_600_000 + 60_000),
      outputPayloadJson: null,
    },
  ];

  return [...realRunning, ...fabricated];
}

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
