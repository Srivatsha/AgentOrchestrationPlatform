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
- [ ] Confirm §23's defaults with the owner, and record any changes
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
