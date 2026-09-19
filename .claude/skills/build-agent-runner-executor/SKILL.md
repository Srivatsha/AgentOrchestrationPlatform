---
name: build-agent-runner-executor
description: Tier 2.5 — the integration point. Interprets a workflow graph as a real Durable Task Framework orchestration, calling Harness, Toolkit, and Runtime for real.
---

# Build: Agent Runner / Executor

## Tier & dependencies
- Tier: 2.5 — the integration seam, not a parallel Tier 2 item
- Depends on: `build-workflow-registry`, `build-agent-harness`, `build-agent-toolkit`, `build-agent-runtime` **substantially done**, not just interface-stubbed — this is where their real implementations meet for the first time since `build-walking-skeleton`
- Blocks: nothing downstream in the dependency graph, but every end-to-end test from here on runs through this component

## Source of truth
- `planning/component-technical-specification.md` §7 — `IWorkflowOrchestrator`, `INodeExecutor`, `INodeExecutorRegistry`, full contracts, including the non-negotiable determinism rule
- `planning/platform-flow-atlas.html` §02, §03 — the sample workflow's loop-back edge and HITL wait, and the run-state machine this component's status updates drive
- The notes `build-walking-skeleton` fed back after Tier 0 — read them before writing the "real" version of the interpreter this chunk extends

## Scope
This is the walking skeleton's graph interpreter, extended: real node types backed by the now-real Harness/Toolkit/Runtime, the human-approval wait via `WaitForExternalEvent`, and the hard iteration-ceiling safety net.

## Deliverables
- [ ] `IWorkflowOrchestrator.RunAsync` — zero direct I/O or non-determinism in the orchestrator function body, full stop; anything side-effecting happens inside an `INodeExecutor` invoked as a DTF activity
- [ ] `INodeExecutor` implementations for every node type in the sample workflow (`platform-flow-atlas.html` §02): an action node (calls Harness or Toolkit), a decision node, and the human-approval node (`context.WaitForExternalEvent`, resolved by `build-approvals-hitl`)
- [ ] `INodeExecutorRegistry` — adding a node type never requires touching the interpreter's core loop
- [ ] Hard iteration ceiling enforced independent of any graph-authored exit condition
- [ ] Orchestrator versioning strategy: new logic ships under a new version identifier; in-flight runs finish on the old version

## Definition of done
- [ ] Replay test: serialize a partial orchestration history, restart the host process, confirm it resumes correctly — this is the most important test in the whole platform and should be run against every node type, not just one
- [ ] Every `INodeExecutor` is idempotent, or explicitly documents why it's safe not to be
- [ ] `NodeContext` never carries a raw credential — only a reference the executor exchanges via the Broker at the moment of use
- [ ] The end-to-end walking-skeleton scenario now passes against the real Harness/Toolkit/Runtime, not the Tier 0 stand-ins — this is the proof that Tier 2 actually integrates

## Do not
- Do not put non-deterministic calls (`DateTime.Now`, unseeded randomness, direct I/O) inline in the orchestrator function body — this is the single easiest way to corrupt production replay
- Do not special-case the human-approval node's wait mechanism outside the same `INodeExecutor` contract every other node type uses
