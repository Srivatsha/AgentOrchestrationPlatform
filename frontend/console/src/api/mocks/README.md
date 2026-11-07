# Mock layer — what's mocked, and why

This directory (MSW — Mock Service Worker) intercepts exactly two routes, and no others. Both
exist because of the same underlying cause: a cross-document contract gap between
`planning/component-technical-specification.md` §1 (the Console client contracts) and §3 (the
gateway's own brief), logged in full in `.claude/build-status.md`'s `build-console-ui` row and
its 2026-10-01 Escalation log entry.

## The one mocked route

**`GET /api/v1/approvals`** (pending-approvals list) -- `IApprovalClient.listPendingTasks(assignee)`
is served from fixture tasks in `fixtures.ts` so `ApprovalInboxPage` has something to render in mock
mode. That page and its fixtures belong to `build-approval-inbox-ui`, which replaces this mock.

## What is deliberately NOT mocked

Every run route is a real Gateway route and is never intercepted here: `GET /api/v1/runs` (server-side
filters and cursor paging), `GET /api/v1/runs/{id}`, `GET /api/v1/runs/{id}/timeline`,
`POST /api/v1/runs`, `POST /api/v1/runs/{id}/cancel` and `POST /api/v1/runs/{id}/rerun`. (The run
list was mocked until 2026-10-30, then real; its fixtures were removed with the Execution console.)
A failed real call must always surface to the user as an honest error, never silently fall back to
mock data.
