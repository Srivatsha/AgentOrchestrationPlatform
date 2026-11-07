---
name: build-run-status-sync
description: Tier 6 — keeps execution.RunHistory accurate without anyone opening a run, so lists, filters, and metrics can be trusted.
---

# Build: Run Status Sync

## Tier & dependencies
- Tier: 6
- Depends on: `build-run-operations`
- Blocks: `build-execution-console`, `build-operations-console`, and the `build-platform-dashboard` revision

## Source of truth
- `planning/component-technical-specification.md` §§7, 22, and 23
- Architect Cable's run-status question and Architect Longshot's conditions C1 and C6, in the ledger

## Scope
`UpdateStatusAsync` is only called from `DtfReconcilingWorkflowRunReader`, the single-run read path. The Runner now records `Running`, but no writer records a final status when nobody opens the run. First confirm this on real data, then fix it.

## Deliverables
- [ ] Confirm the problem with a run that nobody opens, and record the result
- [ ] Runner records `Paused`, `Retrying`, and final statuses as they happen, without adding replay-breaking orchestration commands
- [ ] A guard stopping a final status from being overwritten by a later, stale update
- [ ] A one-off repair for existing rows stuck in a non-final status
- [ ] Remove or justify the read-time reconcile path

## Definition of done
- [ ] A run nobody reads reaches its correct final status in `execution.RunHistory`
- [ ] A `Paused` run shows `Paused` in the list while waiting, then returns to `Running`
- [ ] Existing replay tests pass, and a restart mid-run produces no duplicate or wrong status
- [ ] The repair is safe to run twice and reports what it changed
- [ ] Full backend test suite passes

## Do not
- Do not perform I/O in the orchestrator body
- Do not add a ninth run status
- Do not run the repair against a shared database without the owner's approval
