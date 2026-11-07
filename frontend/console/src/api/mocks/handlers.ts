/**
 * File: handlers.ts
 * MSW request handlers for the one gateway capability the approval inbox still mocks:
 * `GET /api/v1/approvals` (pending-approvals list). The run routes (`GET /api/v1/runs`, run detail,
 * timeline, cancel, rerun) are real Gateway routes and are NOT handled here, so they always fall
 * through to the real network (or Vite's `/api` proxy to the real gateway) even when the mock
 * worker is running. Component tests mock the client interfaces instead of the network.
 */
import { http, HttpResponse } from 'msw';
import { buildMockApprovalTasks } from './fixtures';

export const handlers = [
  http.get('/api/v1/approvals', () => {
    const tasks = buildMockApprovalTasks().map((t) => ({
      taskId: t.taskId,
      runId: t.runId,
      assignee: t.assignee,
      reason: t.reason,
      createdAt: t.createdAt.toISOString(),
      slaDueAt: t.slaDueAt ? t.slaDueAt.toISOString() : null,
      status: t.status,
    }));
    return HttpResponse.json(tasks);
  }),
];
