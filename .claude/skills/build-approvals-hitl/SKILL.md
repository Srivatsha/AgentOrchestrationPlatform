---
name: build-approvals-hitl
description: Tier 2 — the human-approval task lifecycle that pauses and resumes a waiting workflow orchestration.
---

# Build: Approvals / HITL Service

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`
- Blocks: `build-web-api-gateway` (Console's task inbox calls through it), `build-agent-runner-executor` (its `WaitForExternalEvent` resolution comes from here)

## Source of truth
- `planning/component-technical-specification.md` §5 — `IApprovalTaskService`, `INotificationChannel`, `IWorkflowEventPublisher`, full contracts
- `planning/data-model-specification.md` §4.4, §8.4 — the `hitl.*` schema this owns
- `planning/platform-flow-atlas.html` §03 — the run-state diagram this service's `ResolveAsync` call transitions (`Paused` → `Running` or `Cancelled`)

## Scope
Own `hitl.ApprovalTasks`, `NotificationLog`, `SlaEscalations`. This service depends on `IWorkflowEventPublisher` as an abstraction — it must not take a direct dependency on the Durable Task Framework client SDK, so the execution engine can change later without touching this service.

## Known production defects — found during Tier 2.5 (`build-agent-runner-executor`), ~2026-09-30, not fixed here

This chunk is `Post-Completion: Approved` and these are **not** reasons to revisit that verdict — they're real gaps found by a downstream chunk's independent verification, logged here (and in the ledger's Escalation log) rather than silently worked around, per the cross-chunk-finding precedent already established by `build-agent-toolkit`/`build-agent-runtime`/`build-web-api-gateway`. `build-agent-runner-executor` was explicitly forbidden from editing this chunk's files to resolve them (editing an already-Approved sibling isn't its call), so it worked around both strictly inside its own test harness. Both need a real revision pass on this chunk before the platform is actually deployable:

1. **`src/ApprovalsHitl/AgentPlatform.ApprovalsHitl.Api/Program.cs` wires `UseTenantResolution()` with no authentication middleware at all** — no `UseAuthentication()`/`UseAuthorization()`/`AddJwtBearer()` anywhere in the file. Every real request to this service resolves no tenant and 401s. The service is non-functional as actually deployed, despite passing its own test suite (which exercises the application/infrastructure layers directly, never the real hosted `Api` pipeline end to end).
2. **`InMemoryWorkflowEventPublisher` is still the registered production default** in `ApprovalsHitlServiceCollectionExtensions.cs` — its own header already called this out as "an integration point pending Tier 2.5," but nothing in this chunk's own composition root was ever updated to wire the real DTF-backed publisher once that dependent chunk existed. **Net effect: in the platform's actual production wiring today, resolving an approval raises no DTF event, so a human-approval node hangs forever** — this is a silent, severe defect in the platform's headline HITL feature, not a cosmetic gap. (`build-agent-runner-executor`'s own `DurableTaskWorkflowEventPublisher` is real and correct, and proves the mechanism works — it's just never reached in production because this chunk's own DI wiring doesn't call it.)
3. **`AgentPlatform.MultiTenancy.Tests.IgnoreQueryFiltersConventionTests.EveryIgnoreQueryFiltersCall_CarriesTheOverrideMarkerComment` genuinely fails against this chunk** — found during Tier 2.5's full-solution regression run, confirmed pre-existing and untouched by that chunk's four commits. Missing the required override-marker comment on `tests/AgentPlatform.ApprovalsHitl.Tests/Integration/SlaMonitorRealDbIntegrationTests.cs:104` and `.../TestSupport.cs:55`'s `IgnoreQueryFilters()` calls. Lower severity than defects 1-2 (a convention-compliance gap, not a functional break), but part of the same revision pass since it's the same chunk and the same root cause (shipped without its own real hosted pipeline/full-regression check).

## Deliverables
- [ ] `IApprovalTaskService.CreateAsync` — resolves assignees, fans out through every configured `INotificationChannel`, never blocking task creation on a notification failure
- [ ] `IApprovalTaskService.ResolveAsync` implemented as a **conditional database update** (`WHERE Status = 'Pending'`), not read-then-write, so a double-resolve race affects zero rows on the second caller
- [ ] At least one real `INotificationChannel` (email or Teams)
- [ ] SLA monitor sweep writing `SlaEscalations` on breach, cancelling pending escalation notifications on resolution

## Definition of done
- [ ] Concurrency test: two simultaneous `ResolveAsync` calls on the same task — exactly one succeeds, the other gets `TaskAlreadyResolvedException`
- [ ] SLA monitor tested with a fake clock, not real elapsed time
- [ ] Only a task's resolved assignee (or an explicit override role) can resolve it — enforced against the stored assignee record server-side
- [ ] Resolution correctly raises the external event that a real paused Durable Task Framework orchestration is waiting on (validate this against `build-agent-runner-executor`'s orchestrator once that chunk exists — flag it as an integration test, not just a unit test)

## Do not
- Do not implement `ResolveAsync` as a read-then-write — that reintroduces the exact race this design is meant to close at the database level
- Do not reference the DTF client SDK directly in this service — go through `IWorkflowEventPublisher`
