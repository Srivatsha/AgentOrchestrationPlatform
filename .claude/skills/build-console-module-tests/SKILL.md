---
name: build-console-module-tests
description: Tier 8 — adds the tests and documentation the Console modules brief requires, then requests the chunk's re-review.
---

# Build: Console Module Tests and Documentation

## Tier & dependencies
- Tier: 8 — last in this tier
- Depends on: `build-console-module-fixes`, `build-queue-operations`, `build-project-scoping`, `build-console-design-system`, `build-console-permission-gating`
- Blocks: approval of `build-console-orchestrator-modules`

## Source of truth
- Gaps G1–G3, G18, and G19 in the `build-console-orchestrator-modules` ledger row
- The Documentation convention in `planning/component-technical-specification.md`

## Deliverables
- [ ] Make the full Console suite reliable under load (added 2026-11-07): 7–17 different test files fail in full runs and pass alone. Find the shared cause (timers, unawaited state, jsdom setup, test timeouts), fix it, and prove three consecutive full runs pass
- [ ] Fakes for the five client interfaces in `test/fakeClients.ts`
- [ ] Component tests for the Dashboard, Projects, Queues, Assets, and Personas pages
- [ ] Credential safety test over rendered output, payloads, and console logs
- [ ] Personas test proving a server 403 shows as an error
- [ ] Tests for each HTTP client, and real-implementation tests for `EfAssetManagementReader` and `EfWorkQueueManagementService`
- [ ] Doc comments on every function the review listed, and any others found
- [ ] Request an Architect re-review of `build-console-orchestrator-modules`

## Definition of done
- [ ] Each DoD item in `build-console-orchestrator-modules/SKILL.md` maps to a passing test
- [ ] Tests mock client interfaces, never the network layer, apart from HTTP client tests
- [ ] Full backend and Console test suites pass

## Do not
- Do not weaken a test to make it pass; report the defect instead
- Do not change product behavior here
