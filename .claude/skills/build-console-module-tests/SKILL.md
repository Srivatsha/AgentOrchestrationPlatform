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

## Current state (checked by the coordinator, 2026-11-11)
- **Base:** `build-project-scoping` is approved on branch `feat/project-scoping` (merged with master `0dc9d6d`) and waiting for the owner's merge. Start this chunk from that branch; the project scope is now a `useProjectScope` hook over `?projectId=`, and `ProjectContext` is gone.
- **Many tests already exist:** Dashboard, Projects, Queues, Assets, Personas and Approvals page tests, client tests and `src/features/projects/projectScope.test.tsx` were added by later chunks (module fixes, queue operations, permission gating, design system, asset secrets, project scoping). Audit each deliverable against what exists and add only what is missing; list what was already covered in the report.
- **Flakiness today:** recent full runs (903 tests, 101 files) mostly pass. The one recurring failure is `src/features/studio/components/TestRun/TestRunDialog.test.tsx` > "pre-fills the last input and plain Enter on Run runs with it", which fails in some full runs and passes alone. Earlier, 7-17 files failed under load. Find the cause (timers, unawaited state, jsdom, timeouts) and prove three consecutive full runs pass.
- **Known trap:** running vitest from a lowercase `c:\` working directory loads vitest twice and fails every file with "failed to find the runner". Always run from an upper-case `C:\` path.
- **Backend tests** (`EfAssetManagementReader`, `EfWorkQueueManagementService`) need `AGENTPLATFORM_TEST_DATABASE`; tests refuse to run without it and always refuse AgentPlatformDev.
- **Parallel chunk:** `build-agent-invoke` (C:\wt\invoke) edits Studio's property editor and node types. Stay out of those; fixing `TestRunDialog.test.tsx` is fine.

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
