/**
 * File: handlers.ts
 * MSW request handlers for exactly the two gateway capabilities that do not exist yet:
 * `GET /api/v1/runs` (paged run list) and `GET /api/v1/approvals` (pending-approvals list).
 * Every other route (`GET /api/v1/runs/{runId}`, `POST /api/v1/approvals/{taskId}/resolve`,
 * `POST /api/v1/dev-auth/token`) is intentionally NOT handled here, so those requests always
 * fall through to the real network (or Vite's `/api` proxy to the real gateway) even when the
 * mock worker is running -- resolve() must always hit the real, honest 503, never a faked
 * success.
 */
import { http, HttpResponse } from 'msw';
import { buildMockApprovalTasks, buildMockRuns } from './fixtures';
import type { RunSummaryHttpResponse } from '../types';

/** Serializes a `RunSummary` view model back to the wire shape the real gateway would send. */
function toWireRunSummary(run: ReturnType<typeof buildMockRuns>[number]): RunSummaryHttpResponse {
  return {
    runId: run.runId,
    status: run.status,
    workflowVersionId: run.workflowVersionId,
    startedAt: run.startedAt ? run.startedAt.toISOString() : null,
    completedAt: run.completedAt ? run.completedAt.toISOString() : null,
    outputPayloadJson: run.outputPayloadJson,
  };
}

export const handlers = [
  http.get('/api/v1/runs', () => {
    const items = buildMockRuns().map(toWireRunSummary);
    return HttpResponse.json({ items, nextCursor: null });
  }),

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
