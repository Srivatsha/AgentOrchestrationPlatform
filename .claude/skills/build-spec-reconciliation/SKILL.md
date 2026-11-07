---
name: build-spec-reconciliation
description: Tier 8 — planning only: writes the owner's decisions into the specs and briefs so the revision chunks are not blocked by stale documents.
---

# Build: Spec Reconciliation

## Tier & dependencies
- Tier: 8 — first in this tier; can run at any time because it changes no code
- Depends on: `build-data-model-migrations`
- Blocks: `build-console-module-fixes`, `build-queue-operations`, `build-project-scoping`, and the `build-platform-dashboard` revision

## Source of truth
- `planning/component-technical-specification.md` §23's default decisions
- The Pre-Start mismatches recorded in the `build-platform-dashboard` and `build-console-orchestrator-modules` ledger rows

## Deliverables
- [ ] Write the §23 defaults, which the owner confirmed on 2026-11-07, into the sections they affect
- [ ] Record decisions made since the plan (added 2026-11-07):
  - §1: the Console nav groups.
  - §1: the approval resolve idempotency key is the task plus the page load, not the task ID alone.
  - §22: cancel is a stored request plus the `RunCancelRequested` event; rerun uses the currently promoted version and returns 409 for a deleted workflow; approval task creation is idempotent; migration `0030`; the cleanup and old-run child limits.
  - §§1 and 4: the Release console split and the release-overview read.
  - Atlas §§02–04: the cancel path, `Dispatched` as the engine's Pending state, and rejection ending `Cancelled`.
- [ ] §19: ratify one summary call, allowed read-only SQL, `GetProjectMetricsAsync`, the window type, and session card wording; fix the `ProjectId` contradiction and cost ledger ownership
- [ ] §1 and the console modules brief: Project-tab scoping and URL-held selection
- [ ] §16: manual re-queue contract and the meaning of retry history
- [ ] §§15–17: add `IAssetManagementReader`, `IWorkQueueManagementService`, and `IProjectService.UpdateAsync`
- [ ] Add the open items to the ledger's Escalation log

## Definition of done
- [ ] Every Pre-Start mismatch in those two ledger rows is resolved or explicitly still open
- [ ] An Architect finds no remaining conflict between the amended specs and both chunks' briefs

## Do not
- Do not change application code
- Do not record a decision the owner has not confirmed as final
