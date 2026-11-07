---
name: build-queue-consumer
description: Tier 11 — makes queue items actually run: a queue trigger or node claims items, starts work, and records success or failure.
---

# Build: Queue Consumer

## Tier & dependencies
- Tier: 11
- Depends on: `build-queue-operations`, `build-agent-runner-executor`, `build-workflow-registry`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§4, 7, and 16

## Scope
Nothing in the repo calls `IQueueConsumer` outside the Queues service, so items are never processed.

## Deliverables
- [ ] A Queue trigger type that starts one run per claimed item, with the item as input
- [ ] Complete or fail the item from the run's outcome, including cancel
- [ ] Studio's Triggers panel can create the trigger
- [ ] A configurable concurrency limit, respecting tenant run quotas

## Definition of done
- [ ] Concurrent consumers never process one item twice
- [ ] A worker crash leaves the item recoverable by the abandoned-item sweep
- [ ] Retry limits end in `Failed` with the error visible in the Console
- [ ] Full test suites pass

## Do not
- Do not bypass tenant quotas or the promoted-version rule
