---
name: build-console-ui
description: Tier 3 — the authenticated React console for viewing runs and resolving approval tasks.
---

# Build: React + TypeScript Console

## Tier & dependencies
- Tier: 3 (parallel with `build-agent-studio-ui`)
- Depends on: `build-web-api-gateway`'s published OpenAPI contract (a stub/mock server generated from it is enough to start — don't wait for every endpoint to be fully implemented)
- Blocks: nothing

## Source of truth
- `planning/component-technical-specification.md` §1 — `IWorkflowRunReadClient`, `IApprovalClient`, full contracts including the resolve-race handling
- `planning/platform-flow-atlas.html` §03, §04 — the run-state machine the run-detail view should reflect, and the Approver persona's task-inbox flow

## Scope
Renders state; owns no business logic. RBAC route guards are UX only — the authority is always the Web API's server-side check.

## Deliverables
- [ ] `IWorkflowRunReadClient` / `IApprovalClient` implementations against the real (or mocked, early on) Web API
- [ ] Run list/detail views, with the detail view replaying the DTF-history-derived timeline once `build-agent-runner-executor` exposes it
- [ ] Task inbox: list pending approvals, resolve with optimistic UI reconciled against the 409-already-resolved race
- [ ] `TenantContext` resolved once at session start, threaded via React context

## Definition of done
- [ ] Component tests mock the client interfaces, never the network layer directly
- [ ] E2E test covers the double-resolve race (two tabs resolving the same approval task)
- [ ] Tokens stored in memory or an HttpOnly cookie, never `localStorage`
- [ ] Every write action re-validates server-side; no client-side check is ever the actual authority

## Do not
- Do not implement any workflow-graph editing here — that's `build-agent-studio-ui`
- Do not hand-roll a second tenant-resolution mechanism — read whatever `build-web-api-gateway` exposes about the current session's tenant
