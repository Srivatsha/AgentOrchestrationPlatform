---
name: build-queues-service
description: Tier 4 — transactional work-item queues (UiPath's "Queues"), a claim/complete/fail execution paradigm alongside the platform's own cyclic-graph workflows.
---

# Build: Work Queues Service

## Tier & dependencies
- Tier: 4 (parallel with other Tier 4 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`
- Blocks: `build-platform-dashboard`, `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §16 — `IQueueWriter`, `IQueueConsumer`, `IQueueMaintenanceService`
- `planning/data-model-specification.md` §4.1 — `queues.WorkQueues`, `queues.QueueItems`, `IX_QueueItems_Claimable`

## Scope
Own `queues.WorkQueues` and `queues.QueueItems`. This is the platform's first table-level
conditional-update concurrency control outside Approvals/HITL's `ResolveAsync` — read that
chunk's own implementation and tests before starting, the identical race (two callers racing to
claim the same row) is being solved here with the same discipline (a single atomic `UPDATE`, never
read-then-write), applied to `ClaimNextAsync` instead of `ResolveAsync`.

## Deliverables
- [ ] `IQueueWriter.AddItemAsync` — insert-first idempotent on `(QueueId, Reference)` when a
      `Reference` is supplied, mirroring `IApprovalTaskService.CreateAsync`'s and the Gateway's
      run-start idempotency-key pattern; a retried add with the same `Reference` returns the
      existing `ItemId`, never a duplicate row
- [ ] `IQueueConsumer.ClaimNextAsync` — a single conditional `UPDATE ... OUTPUT` claiming exactly
      one `New` item per call, ordered by the queue's claim strategy (priority, then `CreatedAt`),
      stamping `ProcessedByConsumerId`/`StartedAt` atomically with the claim
- [ ] `IQueueConsumer.CompleteAsync`/`FailAsync` — conditional on `(ItemId, ProcessedByConsumerId)`
      matching the actual claim holder; `FailAsync` requeues to `New` when under `MaxRetries`,
      moves to `Failed` once exhausted
- [ ] `IQueueMaintenanceService.RequeueAbandonedItemsAsync` — driven by an injected clock
      abstraction (fake-clock testable, same pattern as the SLA monitor), sweeping items stuck
      `InProgress` past a stale threshold back to `New`

## Definition of done
- [ ] Concurrency test: N consumers (N > item count) racing `ClaimNextAsync` against the same
      queue — every real item claimed exactly once, zero double-claims, proven by assertion on
      claimed-item identity sets, not just a non-crash
- [ ] Idempotent-add test: two concurrent `AddItemAsync` calls with the same `Reference` produce
      exactly one row and both calls return the same `ItemId`
- [ ] A consumer attempting to `CompleteAsync`/`FailAsync` an item it does not hold the current
      claim on is rejected — proven with a real second-consumer test, not just a code-review claim
- [ ] `IQueueMaintenanceService` tested with a fake clock; an item artificially aged past the
      threshold is requeued, one aged less is not
- [ ] `IX_QueueItems_Claimable`'s real query plan checked against `ClaimNextAsync`'s actual SQL
      (e.g. via `SET STATISTICS XML` / execution plan inspection), not assumed from the column list alone

## Do not
- Do not implement `ClaimNextAsync` as a read (`SELECT` candidates) followed by a separate
  `UPDATE` — that reopens the exact race this design exists to close, the same lesson already
  learned once in `build-approvals-hitl`
- Do not let `FailAsync` leave `RetryCount` enforcement to the caller — the ceiling is enforced
  inside this service
- Do not give a consumer any way to complete/fail an item by `ItemId` alone without also matching
  its own `ProcessedByConsumerId` — that would let one consumer silently close another's claimed work
