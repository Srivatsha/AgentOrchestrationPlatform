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
- `planning/component-technical-specification.md` §19 — `IPlatformMetricsService`
- `planning/component-technical-specification.md` §12's "Known limitation" note on `TenantId` chains — every cross-schema join in this chunk must resolve through each owning component's own tenant-filtered read path, never a raw `DbContext` reaching into another schema's tables directly

## Scope
**No new tables.** This chunk adds new controllers to the already-`Approved`
`AgentPlatform.WebApiGateway.Api` project — the same kind of additive change already made once in
Tier 3 for the connector-catalog endpoint. It is read-only by construction: every method on
`IPlatformMetricsService` queries across `execution.RunHistory`, `hitl.ApprovalTasks`,
`queues.QueueItems`, `observability.CostLedger`, and Agent Runtime's session table, through each of
those components' own existing read abstractions — this chunk does not invent a second way to read
data another service already owns reading.

## Deliverables
- [ ] `GetRunSummaryAsync` — per-status counts and a success rate (`Completed / (Completed + Failed)`, excluding still-`Running`/`Queued` rows from the denominator) over a `(TenantId, ProjectId?, TimeWindow)` scope
- [ ] `GetApprovalSlaSummaryAsync` — pending count, breached-SLA count, median resolution time over resolved tasks in the window
- [ ] `GetQueueThroughputAsync` — items processed/failed/pending and average processing time, optionally scoped to one queue
- [ ] `GetCostSummaryAsync` — a rollup of `observability.CostLedger`; this method adds no new cost-tracking logic, only aggregates what Observability already records
- [ ] `GetAgentActivitySummaryAsync` — active/total session counts by status over the window

## Definition of done
- [ ] Every method tested with a seeded window containing a representative mix (some Completed, some Failed, some still Running) asserted against hand-computed expected values, not just "it returns 200"
- [ ] `GetRunSummaryAsync` with a `ProjectId` filter tested against two projects' runs in the same tenant, confirming cross-project leakage is zero
- [ ] A window with zero matching rows returns a zeroed/empty result from every method, never null or an exception
- [ ] Grep/code-review confirms zero `INSERT`/`UPDATE`/`DELETE` anywhere in this controller set
- [ ] Every cross-schema read goes through the owning component's existing read interface (e.g. `IWorkflowRunReader`-equivalents) — grep for any direct `DbContext` usage reaching into a schema this chunk doesn't own, and treat a hit as a blocking finding

## Do not
- Do not add a table of its own — this chunk is a pure aggregator; if a metric genuinely needs persisted state (a precomputed rollup table, say), that's a new chunk proposal against the planning docs, not something to add here unreviewed
- Do not bypass another component's tenant-filtered read path to "simplify" a join — the known `ApplyTenantFilters` limitation (component spec §12) means a shortcut here is exactly how a cross-tenant leak would slip in
- Do not let a `ProjectId` filter accept a project id without validating it through `IProjectReader` (§15) for the caller's own tenant first
