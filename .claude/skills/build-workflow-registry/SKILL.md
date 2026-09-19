---
name: build-workflow-registry
description: Tier 2 — versioned workflow graph storage, environment promotion, and triggers/scheduling.
---

# Build: Workflow Registry & Scheduler

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`
- Blocks: `build-web-api-gateway`, `build-agent-runner-executor` (both read promoted graphs from here)

## Source of truth
- `planning/component-technical-specification.md` §4 — `IWorkflowDefinitionStore`, `IPromotionService`, `ITrigger`, full XML-doc'd contracts
- `planning/data-model-specification.md` §4.2, §8.2 — the `registry.*` schema this component owns exclusively

## Scope
Own everything under the `registry` schema. This service is the only writer to `WorkflowDefinitions`, `WorkflowVersions`, `WorkflowPromotions`, `PromotionHistory`, `CredentialScopeDeclarations`, and `Triggers` — every other component reads through this service's API, never the tables directly.

## Deliverables
- [ ] `IWorkflowDefinitionStore.SaveDraftAsync` / `GetPromotedGraphAsync`, including the content-hash no-op check and server-side structural graph validation (never trust client-side validation alone)
- [ ] `IPromotionService.PromoteAsync` / `RollbackAsync`, with maker-checker enforced server-side
- [ ] At least the cron and webhook `ITrigger` implementations; design the interface so file-arrival and queue-message triggers slot in later without touching the scheduler loop
- [ ] The scheduler loop itself, polymorphic over registered `ITrigger` instances

## Definition of done
- [ ] A promoted version's `GraphDocument` cannot be mutated through this service's API (the DB trigger from `build-data-model-migrations` is the backstop, not the primary guard — this service must refuse the request itself, first)
- [ ] Promotion requires a different user than the version's author, configurable per tenant policy
- [ ] Rollback is a first-class API call, not "re-promote an old version by hand"
- [ ] Trigger evaluation is idempotent — a scheduler restart re-firing a cron trigger must not double-start a run (test this explicitly)
- [ ] Every `ITrigger` implementation is unit-tested in isolation with a fake `TriggerContext`, per the component spec's testing checklist

## Do not
- Do not let Studio or the Web API write directly to `registry.*` tables — they call this service's API
- Do not accept a webhook trigger's payload without authenticating the caller first (shared secret or mTLS)
