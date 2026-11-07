---
name: build-queue-operations
description: Tier 8 — makes queues operable from the Console: add items, re-queue failures, see why they failed, page through them, and watch them live.
---

# Build: Queue Operations

## Tier & dependencies
- Tier: 8
- Depends on: `build-spec-reconciliation`, `build-console-module-fixes`, `build-queues-service`
- Blocks: `build-queue-consumer`, `build-console-module-tests`

## Source of truth
- Gaps G7–G10 in the `build-console-orchestrator-modules` ledger row
- `planning/component-technical-specification.md` §§1, 16, and 23

## Deliverables
- [ ] Add item dialog using the existing `addItem` client
- [ ] Re-queue API and action for Failed or Abandoned items, requiring `queues.manage`. Re-queue keeps the last `ExceptionMessage` until the next attempt replaces it (owner decision 2026-11-07)
- [ ] The stale-claim sweep writes `Abandoned` for an item whose claim went stale, instead of only `New` or `Failed`, so a crashed worker is distinguishable from a real failure (owner decision 2026-11-07, spec §16)
- [ ] Show the last error, start and end times, and retry count for each item
- [ ] Pagination and a status filter
- [ ] Polling reconciled by item, not a naive full re-fetch, pausing while the tab is hidden

## Definition of done
- [ ] Re-queue is tested against the real service, including a refused permission and an item in the wrong state
- [ ] Re-queue cannot race with a worker claiming the same item
- [ ] Component tests mock `IQueueClient` and cover loading, empty, error, and 403 states
- [ ] Full backend and Console test suites pass

## Do not
- Do not add a per-attempt history table unless the owner changes §23's default
- Do not make item polling reset the user's page or filters
