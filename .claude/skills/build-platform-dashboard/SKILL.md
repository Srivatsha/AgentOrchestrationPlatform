---
name: build-platform-dashboard
description: "Tier 4.5 — read-only cross-schema metric rollups (runs, approvals, queues, cost, agent activity) hosted as new controllers in the already-Approved Web API Gateway."
---

# Build: Platform Dashboard (Metrics Aggregation)

## Tier & dependencies
- Tier: 4.5 (the second integration seam, after Tier 2.5) — do not start until **all four** Tier 4 chunks show `Post-Completion: Approved`
- Depends on: `build-projects-service`, `build-queues-service`, `build-assets-service`, `build-identity-access-service` (all Tier 4), `build-web-api-gateway`, `build-observability-library`, `build-agent-runtime` (Tier 1/2, already `Approved`)
- Blocks: `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §19 — `IPlatformMetricsService` (amended 2026-11-07: one `GetDashboardSummaryAsync` call with a private query per metric family, `GetProjectMetricsAsync`, a `DateTimeOffset windowStart` window, read-only tenant-scoped SQL as a recorded exception, and "Recorded sessions" wording; the five-method form below is superseded)
- `planning/component-technical-specification.md` §12's "Known limitation" note on `TenantId` chains — every cross-schema join in this chunk must resolve through each owning component's own tenant-filtered read path, never a raw `DbContext` reaching into another schema's tables directly

## Scope
**No new tables.** This chunk adds new controllers to the already-`Approved`
`AgentPlatform.WebApiGateway.Api` project — the same kind of additive change already made once in
Tier 3 for the connector-catalog endpoint. It is read-only by construction: `IPlatformMetricsService`
queries across `execution.RunHistory`, `hitl.ApprovalTasks`, `queues.QueueItems`,
`observability.CostLedger` (written by the LLM Gateway, §9, not by Observability), and
`security.SessionRecordingIndex`. Amended 2026-11-07: no per-component aggregate read abstraction exists, so the
implementation may use read-only, tenant-scoped SQL (§19 DIP exception, owner decision), guarded by tests that
fail on any write statement and prove two-tenant isolation.

## Deliverables
Amended 2026-11-07: the five per-family methods are now five metric families inside one `GetDashboardSummaryAsync(tenantId, projectId?, windowStart)`, each a private query. Their rules are in §19's Steps:
- [ ] [PROPOSED, awaiting owner confirmation (ledger Escalation log, 2026-11-07)] Runs — in-flight statuses (Queued, Running, Paused) are current counts; Completed, Failed and Cancelled count by `EndedAt` in the window; success rate `Completed / (Completed + Failed)`; the only project-scoped family
- [ ] Approvals — pending and breached counts current; a true median resolution time over tasks resolved in the window
- [ ] [PROPOSED, awaiting owner confirmation (ledger Escalation log, 2026-11-07)] Queues — New and InProgress current; Successful and Failed by `EndedAt` in the window; average processing time
- [ ] Cost — a rollup of `observability.CostLedger`, adding no cost-tracking logic; 64-bit token sums
- [ ] Recorded sessions — active and started-in-window counts from `security.SessionRecordingIndex` (no per-status breakdown, the table has no status column); labelled "Recorded sessions"
- [ ] `GetProjectMetricsAsync(tenantId, projectId)` — the all-time project rollup, project validated through `IProjectReader` first

## Definition of done
- [ ] Every method tested with a seeded window containing a representative mix (some Completed, some Failed, some still Running) asserted against hand-computed expected values, not just "it returns 200"
- [ ] The run family with a `ProjectId` filter tested against two projects' runs in the same tenant, confirming cross-project leakage is zero
- [ ] A window with zero matching rows returns a zeroed/empty result from every method, never null or an exception
- [ ] Grep/code-review confirms zero `INSERT`/`UPDATE`/`DELETE` anywhere in this controller set
- [ ] Amended 2026-11-07: cross-schema reads are read-only, tenant-scoped SQL inside the metrics service (the §19 exception). A test fails on any `INSERT`/`UPDATE`/`DELETE`/`MERGE` there, and a two-tenant test proves each family counts only the caller's tenant; tenant resolves through the owning parent row (RunHistory, WorkQueues), never a direct column on a child that has none
- [ ] Every dashboard read requires `runs.view` and a `ProjectId` is validated through `IProjectReader`, as §19's Security checklist says

## Do not
- Do not add a table of its own — this chunk is a pure aggregator; if a metric genuinely needs persisted state (a precomputed rollup table, say), that's a new chunk proposal against the planning docs, not something to add here unreviewed
- Do not bypass another component's tenant-filtered read path to "simplify" a join — the known `ApplyTenantFilters` limitation (component spec §12) means a shortcut here is exactly how a cross-tenant leak would slip in
- Do not let a `ProjectId` filter accept a project id without validating it through `IProjectReader` (§15) for the caller's own tenant first
