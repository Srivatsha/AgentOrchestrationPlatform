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

**Known integration gap, found during Tier 2 (`build-agent-toolkit`, ~2026-09-24):** `build-agent-toolkit` and `build-agent-runtime` each independently defined an `ISessionHandle` — neither is wrong, since `component-technical-specification.md` never fixes that interface's members, but the two shapes are incompatible as written. This chunk is exactly where that seam gets exercised for real (a Toolkit connector invoked mid-orchestration needs the session a Runtime-produced handle represents), so reconciling the two — either by writing a small adapter, or by proposing one canonical `ISessionHandle` shape and updating both chunks — is real, required first-step work here, not something to discover partway through. Read both chunks' own `ISessionHandle` file headers (they document their reasoning) before deciding which way to resolve it.

**Other cross-chunk resolutions already precedented, worth knowing about**: `build-agent-harness` defined `ILlmClient`/`IToolInvoker` as its own ports mirroring `ILlmGateway`/`IToolConnector`'s real signatures (§9/§10), since §8 only named them in prose — this chunk will be gluing the real `ILlmGateway`/`IToolConnector` implementations to whatever calls into the Harness, so check whether Harness's mirrored ports need a thin adapter here too, or compose cleanly as-is.

**Known gotcha from `build-agent-runtime` (Tier 2), relevant since this chunk almost certainly spawns/kills a real host process for its own replay test**: if any test fixture starts a child process (e.g. a real Runner host, for the process-kill/restart replay proof this chunk's own Definition of Done requires) with redirected stdout/stderr, drain those streams continuously (`BeginOutputReadLine`/`BeginErrorReadLine` for a long-lived process; concurrent, not sequential, `ReadToEndAsync` for a short-lived one). An undrained redirected pipe fills its OS buffer, the child's next log write blocks forever, and the process goes silently unresponsive — indistinguishable from the outside from a slow database or network call. `build-agent-runtime` lost hours diagnosing exactly this as a "SQL Server outage" before finding the real cause.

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
