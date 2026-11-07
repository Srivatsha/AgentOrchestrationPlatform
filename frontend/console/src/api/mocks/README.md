# Mock layer — what's mocked, and why

This directory (MSW — Mock Service Worker) intercepts no routes by default. The approvals list used to
be mocked here; it is a real Gateway route now (list, detail, resolve), so its fixtures were removed
rather than left to drift from the real shape.

## What is deliberately NOT mocked

Every run route is a real Gateway route and is never intercepted here: `GET /api/v1/runs` (server-side
filters and cursor paging), `GET /api/v1/runs/{id}`, `GET /api/v1/runs/{id}/timeline`,
`POST /api/v1/runs`, every `/api/v1/approvals` route, `POST /api/v1/runs/{id}/cancel` and `POST /api/v1/runs/{id}/rerun`. (The run
list was mocked until 2026-10-30, then real; its fixtures were removed with the Execution console.)
A failed real call must always surface to the user as an honest error, never silently fall back to
mock data.
