---
name: build-tenant-guards
description: Tier 8 — validates project IDs on every write and metrics route, so another tenant's project can never be accepted, and returns clean conflict errors.
---

# Build: Tenant Guards

## Tier & dependencies
- Tier: 8 — security fix, can run in parallel with UI chunks
- Depends on: `build-projects-service`, `build-queues-service`, `build-assets-service`
- Blocks: the `build-platform-dashboard` revision

## Source of truth
- Gaps G15–G17 in the `build-console-orchestrator-modules` ledger row, and G7 in the `build-platform-dashboard` row
- `planning/component-technical-specification.md` §§15–17

## Deliverables
- [ ] `EfWorkQueueManagementService` validates `ProjectId` through `IProjectReader`
- [ ] `AssetWriterService` does the same
- [ ] `ProjectsController` metrics route validates the project and returns 404 for an unknown one
- [ ] Duplicate queue name returns a clean 409

## Definition of done
- [ ] Real-implementation tests prove another tenant's project ID is refused on queue create, asset write, and metrics
- [ ] A cross-tenant ID gets the same response as a missing one
- [ ] Full backend test suite passes

## Do not
- Do not trust a client-supplied tenant
- Do not widen this into a general service refactor
