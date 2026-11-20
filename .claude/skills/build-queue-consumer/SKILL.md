---
name: build-queue-consumer
description: Tier 10 (AP milestone, narrowed) — makes queue items actually run: a Queue trigger claims items, starts one run per item with the item as input, and completes or fails the item from the run's outcome, so "process 20 invoices" is 20 contained runs.
---

# Build: Queue Consumer (narrowed for the AP milestone)

## Order and depth
- **Unfrozen and narrowed by the owner, 2026-11-20** for the AP milestone. Email intake turns each email into a queue item; a browser run that downloads many invoices adds one item per PDF; this chunk makes those items run.
- **Order:** starts when `build-email-intake` or `build-platform-audit` finishes (at most two heavy chunks on the machine at once). It must land before phase 2 of `build-ap-demo-lab` (the reference workflow and metrics).
- **Depends on (all merged):** `build-queues-service`, `build-queue-operations`, `build-agent-runner-executor`, `build-workflow-registry`, `build-run-operations`.
- Security depth: **threat note** (queue items are untrusted data passed to runs; tenant and project boundaries; quotas). Run by the **Backend Architect**. Builders: **Backend Dev**, **UI Dev** (only for the Studio trigger option and Console wording). **QA Engineer** is mandatory (concurrency and crash tests); **Security Engineer** reviews the threat note. At most two revision cycles.

## Source of truth
- `planning/component-technical-specification.md` §§4, 7 and 16 (queues, Agent Runner, triggers).
- Owner, 2026-11-20: "yes unfreeze and narrow the chunk", on the recommendation: Queue trigger, one run per item, complete or fail from the outcome, retries ending in Failed, concurrency limit within quotas, crash recovery through the existing sweep, minimal Studio option, and one "start run" seam that ADR 0005 can reuse.

## Current state (verify at pre-start)
- `IQueueConsumer` (`src/QueuesService/AgentPlatform.QueuesService.Application/Interfaces/IQueueConsumer.cs`) exists, but nothing outside the Queues service calls it, so items are never processed.
- Triggers today are `Cron` and `Webhook` (`src/WorkflowRegistry/.../Contracts/TriggerHttpContracts.cs`); the scheduler runs in the Platform API under a SQL lease.
- The abandoned-item sweep exists in the Queues maintenance service (`IQueueMaintenanceService`).

## Deliverables
1. **Queue trigger type.** A trigger of type `Queue` names one queue in the same project and the promoted workflow version for the environment, as other triggers do. The trigger worker (Platform API background service under a SQL lease, beside the scheduler) claims items through `IQueueConsumer` and starts **one run per claimed item**, with the item's payload and reference (id, queue, reference key, attempt) as the run input.
2. **One "start run" seam.** The worker starts runs through a single application-level start-run service, the same path a manual or scheduled start uses (quotas, promoted-version rule, audit). No second start path. ADR 0005 (execution machines) later plugs run requests and machine claims into this seam, so keep it free of host assumptions.
3. **Outcome back to the item.** When the run ends: Completed marks the item Successful; Failed, Cancelled or Rejected marks it Failed with the run's error code and message (redacted, size-capped) and the run id. Use the run-status sync events or a completion hook that already exists; do not poll per item.
4. **Retries.** The queue's retry limit applies: a failed item is retried as a new run until the limit, then stays `Failed` with the last error visible in the Console (queue item detail and the run link).
5. **Concurrency.** Each Queue trigger has a maximum of concurrent runs (default 1, at most a tenant-configured ceiling), and every start still respects tenant run quotas. A trigger at its limit claims nothing.
6. **Crash recovery.** If the worker or a run dies, the item is recovered by the existing abandoned-item sweep and becomes claimable again; no item is processed twice concurrently.
7. **Studio and Console (minimal).** Studio's Triggers panel can create, enable, disable and delete a Queue trigger (queue picker for the project, concurrency limit). The queue item detail shows the run link and the last error. Help: update the Triggers and Queues pages; add a short "Process queue items with a workflow" section.
8. **Audit.** Trigger create, change, enable, disable and delete, and every item outcome written by the consumer, go through `IAuditWriter` (granted and denied alike).

## Definition of done
- Concurrent consumers (two Platform API instances) never process one item twice: a real concurrency test against SQL.
- A worker crash and a run crash each leave the item recoverable by the sweep: a real crash test.
- Retry limits end in `Failed` with the error and run link visible.
- The concurrency limit and tenant quotas are enforced (tests at the boundary).
- A queue in project A cannot start a workflow in project B, and another tenant's queue is the same 404 as a missing one.
- The full AgentRunner suite plus the touched suites (WebApiGateway, PlatformApi, QueuesService, WorkflowRegistry) and the Console vitest and build pass.
- Status docs, implementation log, help pages and the test guide entry are updated.

## Do not
- Do not bypass tenant quotas or the promoted-version rule.
- Do not add a second way to start runs.
- Do not build a queue node inside workflows, dispatcher templates, SLA or priority scheduling, or bulk re-queue: out of scope for the AP milestone.
- Do not treat item payloads as instructions; they are data passed to the run.
