# Mock layer — what's mocked, and why

This directory (MSW — Mock Service Worker) intercepts exactly two routes, and no others. Both
exist because of the same underlying cause: a cross-document contract gap between
`planning/component-technical-specification.md` §1 (the Console client contracts) and §3 (the
gateway's own brief), logged in full in `.claude/build-status.md`'s `build-console-ui` row and
its 2026-10-01 Escalation log entry.

## The two mocked routes

1. **`GET /api/v1/runs`** (paged run list) — §1's `IWorkflowRunReadClient.listRuns(cursor,
   pageSize)` documents calling this route and expecting a `RunSummaryPage`. The real gateway's
   `RunsController` only exposes `[HttpPost]` (start a run) and `[HttpGet("{runId}")]` (get one
   run), and §3's `IWorkflowRunService` only has `StartRunAsync`/`GetRunAsync` — there is no paged
   list anywhere in the stack, because §3 never specified one. `handlers.ts` serves fixture rows
   from `fixtures.ts` so `RunListPage` has something to render.

2. **`GET /api/v1/approvals`** (pending-approvals list) — §1's `IApprovalClient.listPendingTasks
   (assignee)` has no corresponding route or service method on the gateway side either, for the
   same reason: §3 never specified a list endpoint, only resolve. `handlers.ts` serves fixture
   tasks so `ApprovalInboxPage` and `RunDetailPage`'s HITL banner lookup have something to render.

## What is deliberately NOT mocked

`GET /api/v1/runs/{runId}` and `POST /api/v1/approvals/{taskId}/resolve` are real, existing
gateway routes and are never intercepted here, in any configuration. A failed real call (e.g. the
approvals service's current 503, since `UnavailableApprovalTaskService` is what's wired up today)
must always surface to the user as an honest error — never silently fall back to mock data. See
`HttpApprovalClient.ts` and `HttpWorkflowRunReadClient.ts` for the per-method detail.

## How this resolves later

Once `build-web-api-gateway` (or a follow-up chunk) adds real `GET /api/v1/runs` and
`GET /api/v1/approvals` endpoints matching §1's contracts, turning `VITE_USE_MOCKS` off in
`.env.local` is the only change needed here — no client or component code depends on whether a
response came from MSW or the real network.
