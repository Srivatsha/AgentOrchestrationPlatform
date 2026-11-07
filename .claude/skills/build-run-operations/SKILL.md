---
name: build-run-operations
description: Tier 5.5 — the backend of the core run loop: authenticated approvals end to end, cooperative cancel, run again, and the enriched run list API.
---

# Build: Run Operations (backend)

## Tier & dependencies
- Tier: 5.5 — first in the gap closure program
- Depends on: `build-web-api-gateway`, `build-approvals-hitl`, `build-agent-runner-executor`, `build-console-ui`
- Blocks: `build-run-status-sync`, `build-execution-console`, `build-approval-inbox-ui`, `build-permission-enforcement`

## Source of truth
- `planning/component-technical-specification.md` §22 and §23, plus §§3, 5, and 7
- `planning/platform-flow-atlas.html` §§02–04
- `docs/network-isolation-design.md`, which is why the Gateway must not call into the execution plane

## Current state (2026-11-05)
Branch `feat/run-operations`, worktree `C:\wt\run-ops`. Commit `25ee010` holds the backend, with six more uncommitted files in the worktree. The branch is behind `master` by four commits, through `43e10f4`, and 10 files changed on both sides, including the orchestration. `master` now owns migrations `0028` and `0029`, so this chunk's `0028_RunOperations_*` scripts must be renumbered to the next free number. Pre-start was approved by Architect Longshot with conditions C1–C9, recorded in the ledger.

## Scope
Finish the backend and prove the loop works through its APIs. Console work moved to `build-execution-console` and `build-approval-inbox-ui`. Durable status for lists moved to `build-run-status-sync`, so conditions C1 and C6 apply here only as far as the cancel tests need them.

## Deliverables
- [ ] Commit the worktree's uncommitted work, then bring the branch up to current `master`, resolving the 10 overlapping files
- [ ] Record whether `approval.human` task creation worked before these fixes, using the existing reproduction
- [ ] Approvals API authentication, with service tokens unable to resolve tasks
- [ ] Real Gateway approval client, with 403, 404, and 409 mapped and the 503 placeholder removed
- [ ] Inbox API filtered to tasks the caller may resolve, returning real assignee and run context
- [ ] Cooperative cancel from every non-terminal state, including child sub-workflows and branches, ending `Cancelled`
- [ ] Rerun API linked to its source run
- [ ] Run list filters and enriched rows

## Definition of done
- [ ] The atlas §02 approve and reject paths run through the APIs against real services, with no test-only authentication handler; rejection ends `Cancelled`
- [ ] Two concurrent resolves give one success and one "already handled"
- [ ] Forged resolver IDs, unauthenticated calls, and cross-tenant IDs are refused
- [ ] Cleanup is proven or its limit reported: credentials, sessions, and pending tasks after cancel
- [ ] Replay holds for a restart during cancellation and for runs started before this change
- [ ] Every new route has a permission test
- [ ] Full backend test suite passes on the updated branch

## Do not
- Do not add a ninth run status
- Do not make the Gateway call the Credential Broker or Runtime
- Do not use `TerminateInstanceAsync` as the normal cancel path
- Do not read or write `execution.NodeExecutionLog`
- Do not trust a client-supplied tenant, resolver, or canceller
- Do not build Console pages here
