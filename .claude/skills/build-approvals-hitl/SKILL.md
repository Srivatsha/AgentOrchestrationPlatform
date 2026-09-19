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
