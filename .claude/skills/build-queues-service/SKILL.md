---
name: build-queues-service
description: Tier 4 — transactional work-item queues (UiPath's "Queues"), a claim/complete/fail execution paradigm alongside the platform's own cyclic-graph workflows.
---

# Build: Work Queues Service

## Tier & dependencies
- Tier: 4 (parallel with other Tier 4 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`; codes against `build-identity-access-service`'s `IPermissionChecker` interface signature (also Tier 4) without blocking on its completion
- Blocks: `build-platform-dashboard`, `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §16 — `IQueueWriter`, `IQueueConsumer`, `IQueueMaintenanceService`, including the **2026-10-02 corrections** to `ClaimNextAsync`'s signature/remarks and the checklist — read these before starting, they fix real defects found during this chunk's first pre-start review
- `planning/data-model-specification.md` §4.1 — `queues.WorkQueues`, `queues.QueueItems`, `IX_QueueItems_Claimable`, and the corrected `UQ_QueueItems_Queue_Reference` (now a filtered unique index, not a table-level constraint)
- `src/ApprovalsHitl/AgentPlatform.ApprovalsHitl.Infrastructure` — `EfApprovalTaskStore`'s tenant-isolation pattern for a child table with no `TenantId` of its own; this chunk's `ClaimNextAsync` needs the identical pattern

## Scope
Own `queues.WorkQueues` and `queues.QueueItems`. This is the platform's first table-level
conditional-update concurrency control outside Approvals/HITL's `ResolveAsync` — read that
chunk's own implementation and tests before starting, the identical race (two callers racing to
claim the same row) is being solved here with the same discipline (a single atomic `UPDATE`, never
read-then-write), applied to `ClaimNextAsync` instead of `ResolveAsync`.

`queues.QueueItems` carries no `TenantId` of its own (correct per the data model's 3NF argument —
see §16's corrected remarks). Because `ClaimNextAsync` must be raw SQL (no ORM expresses an
`UPDATE TOP(1) ... ORDER BY ... OUTPUT` in one statement), it bypasses the Multi-Tenancy library's
EF query filters entirely — tenant isolation for this one write path must be written into the SQL
itself, joining `queues.WorkQueues` and checking its `TenantId`, the same shape
`EfApprovalTaskStore.TryResolveAsync` already proved for `hitl.ApprovalTasks`.

This chunk also adds its own new migration script — no other chunk creates `queues.WorkQueues`/
`queues.QueueItems` for it. Coordinate the script number with the other three Tier 4 chunks
writing into the same shared, sequentially-numbered `src\DataModel\AgentPlatform.DataModel.Migrations\Scripts\Schema\`
folder: `0014` is reserved for `build-projects-service` (it must apply first). Re-check the folder
fresh immediately before committing to a number.

## Deliverables
- [ ] `IQueueWriter.AddItemAsync` — insert-first idempotent on `(QueueId, Reference)` when a
      `Reference` is supplied, mirroring `IApprovalTaskService.CreateAsync`'s and the Gateway's
      run-start idempotency-key pattern; a retried add with the same `Reference` returns the
      existing `ItemId`, never a duplicate row; a null `Reference` is the ordinary, unlimited case
      (enforced by the filtered index, not a plain table constraint)
- [ ] `IQueueConsumer.ClaimNextAsync(queueId, consumerId, tenantId)` — a single conditional
      `UPDATE ... OUTPUT` claiming exactly one `New` item per call, joined against
      `queues.WorkQueues` and requiring `WorkQueues.TenantId = @tenantId` in the same statement,
      ordered by the one platform-wide claim strategy (priority, then `CreatedAt` — no per-queue
      strategy selector column exists yet, see §16's corrected OCP note), stamping
      `ProcessedByConsumerId`/`StartedAt` atomically with the claim
- [ ] `IQueueConsumer.CompleteAsync`/`FailAsync` — conditional on `(ItemId, ProcessedByConsumerId)`
      matching the actual claim holder; `FailAsync` requeues to `New` when under `MaxRetries`,
      moves to `Failed` once exhausted
- [ ] `IQueueMaintenanceService.RequeueAbandonedItemsAsync` — driven by an injected clock
      abstraction (fake-clock testable, same pattern as the SLA monitor), sweeping items stuck
      `InProgress` past a stale threshold back to `New`
- [ ] `IQueueWriter`/`IQueueConsumer` mutations call through `IPermissionChecker.HasPermissionAsync`
      for `queues.manage` before writing — code against that interface's signature now
- [ ] New migration script: `CREATE SCHEMA queues`, both tables (per the corrected DDL, including
      the filtered `UQ_QueueItems_Queue_Reference` index, not a table-level `UNIQUE` constraint),
      `ref.QueueItemStatusCodes` seed, and an `app_role` grant on the new schema (mirror
      `Scripts\Schema\0011_SecurityGrants_AppRole.sql`'s one-`GRANT`-per-schema pattern in this
      chunk's own script — never edit `0011` itself)

## Definition of done
- [ ] Concurrency test: N consumers (N > item count) racing `ClaimNextAsync` against the same
      queue — every real item claimed exactly once, zero double-claims, proven by assertion on
      claimed-item identity sets, not just a non-crash
- [ ] **Cross-tenant test**: tenant B's `ClaimNextAsync` call against tenant A's real queue id
      claims nothing — the identical isolation proof `build-approvals-hitl` already gave for
      `hitl.ApprovalTasks`, applied here since `QueueItems` has the same no-own-`TenantId` shape
- [ ] Idempotent-add test: two concurrent `AddItemAsync` calls with the same `Reference` produce
      exactly one row and both calls return the same `ItemId`; a null `Reference` never collides
      across items (filtered-index behavior verified directly, not assumed)
- [ ] A consumer attempting to `CompleteAsync`/`FailAsync` an item it does not hold the current
      claim on is rejected — proven with a real second-consumer test, not just a code-review claim
- [ ] `IQueueMaintenanceService` tested with a fake clock; an item artificially aged past the
      threshold is requeued, one aged less is not
- [ ] A real unauthorized-caller test confirms `IQueueWriter`/`IQueueConsumer` mutations are
      rejected server-side when the caller lacks `queues.manage`
- [ ] `IX_QueueItems_Claimable`'s real query plan checked against `ClaimNextAsync`'s actual SQL
      (e.g. via `SET STATISTICS XML` / execution plan inspection), not assumed from the column list alone
- [ ] Running the full migration script set against a database already at the Tier 3 baseline is idempotent

## Do not
- Do not implement `ClaimNextAsync` as a read (`SELECT` candidates) followed by a separate
  `UPDATE` — that reopens the exact race this design exists to close, the same lesson already
  learned once in `build-approvals-hitl`
- Do not implement `ClaimNextAsync`'s tenant check as a post-claim filter or an application-layer
  re-check after the fact — the `WorkQueues.TenantId` predicate must be inside the same atomic
  UPDATE statement that performs the claim
- Do not cache `TenantId`/`ProjectId` directly on `queues.QueueItems` "for convenience" — every
  item-level query reaches scope through its parent `WorkQueues` row, per the 3NF reasoning in the
  data model spec
- Do not let `FailAsync` leave `RetryCount` enforcement to the caller — the ceiling is enforced
  inside this service
- Do not give a consumer any way to complete/fail an item by `ItemId` alone without also matching
  its own `ProcessedByConsumerId` — that would let one consumer silently close another's claimed work
