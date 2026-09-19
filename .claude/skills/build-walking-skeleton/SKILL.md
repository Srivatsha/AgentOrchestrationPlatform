---
name: build-walking-skeleton
description: Tier 0 — one thin vertical slice through the whole platform, built before any component is built in full, to validate the architecture's seams.
---

# Build: Walking Skeleton

## Tier & dependencies
- Tier: 0 (first, alone, sequential — nothing else starts until this reports done)
- Depends on: nothing
- Blocks: every other chunk

## Source of truth
- `planning/platform-flow-atlas.html` §02 (the sample workflow diagram) — build exactly this shape, nothing more
- `planning/component-technical-specification.md` §3, §4, §7, §10 — the interfaces this slice touches
- `planning/component-technical-specification.md`'s **Documentation convention** and **Project structure convention** (near the top, before §1) — both are hard requirements checked at Architect post-completion review, and this chunk sets the precedent every later chunk copies. See the note on shared cores below for how the convention applies to a slice spanning two future components.
- `planning/data-model-specification.md` §4.2, §4.3 — the minimum tables this slice needs

## Scope

One graph, one path, real infrastructure at every hop — no mocks standing in for a component that's actually being validated:

`Studio (or a hand-authored graph JSON) → Workflow Registry (save + promote) → Web API (start run) → Agent Runner hosting a real Durable Task Framework orchestration → one real Agent Toolkit connector (pick the simplest — an HTTP/API connector, not a mainframe one) → Console (poll and show run status)`

Deliberately excluded from this slice: multi-tenancy enforcement, the Credential Broker (use a hardcoded dev credential), the LLM Gateway/Harness (use a static/no-op node instead of a real LLM call), Approvals/HITL, distributed tracing/metrics (full OpenTelemetry is `build-observability-library`'s job). Those are validated by their own chunks later — this slice exists to prove the *shape*, not the whole system. "Basic logging" still means the platform's **Logging convention** (NLog, never the bare console provider) — that convention applies unconditionally to every chunk including this one, not just the components built after it existed.

**Project structure for this slice**: this path spans what will later be two separate components (a Registry-ish stub and the Agent Runner/Executor), but is deliberately one thin slice today. Give it one shared Clean Architecture core and two outer shells, per the "two delivery mechanisms, one core" case in the Project structure convention: `AgentPlatform.Skeleton.Domain` (the graph model — `WorkflowGraphDocument`, node/edge types — zero dependencies), `AgentPlatform.Skeleton.Application` (`Interfaces/` for starting a run and reading its status, `Dtos/` for the request/response shapes, `Services/` for the generic graph-walking logic itself), `AgentPlatform.Skeleton.Infrastructure` (the DTF SQL Server wiring and the HTTP connector — the only project allowed to reference `Microsoft.Azure.DurableTask.Core`/`Microsoft.DurableTask.SqlServer`), and two thin outer projects, `AgentPlatform.Skeleton.Runner` (Worker host) and `AgentPlatform.Skeleton.WebApi` (Api host), each a composition root only. Rename/restructure the already-scaffolded `AgentPlatform.Contracts`/`Runner`/`WebApi` projects into this shape rather than layering it on top.

## Deliverables
- [ ] A single hardcoded or Studio-authored workflow graph with at least one real action node and one terminal node
- [ ] A minimal Workflow Registry (can be a stub service, but the graph document format must match `WorkflowVersions.GraphDocument`'s real schema)
- [ ] A minimal Web API endpoint that starts a Durable Task Framework orchestration for that graph
- [ ] A Runner hosting a real DTF `TaskHubWorker` against a real SQL Server instance (local/dev), interpreting the graph generically (not a hardcoded C# method for this one workflow — that would defeat the point)
- [ ] One real `IToolConnector` implementation actually invoked mid-run
- [ ] A way to observe the run reach `Completed` (even a raw SQL query against `RunHistory` is enough for this tier)

## Definition of done
- [ ] The run survives a Runner process restart mid-execution and resumes from its last checkpoint (this is the single most important thing this tier proves)
- [ ] The graph interpreter is generic — adding a second node type doesn't require touching the orchestrator function's core loop
- [ ] Every assumption in `component-technical-specification.md` §7 (no I/O in the orchestrator body, activity-level idempotency) is verified against working code, not just asserted in the doc
- [ ] A short written note listing anything the specs got wrong or had to change to make this work — feed this back into the relevant chunk `SKILL.md` before Tier 1 starts

## Do not
- Do not build this as a special case you'll throw away — the graph interpreter written here is the seed of `build-agent-runner-executor`
- Do not add the other 13 components "while you're in there" — if it's not on the path above, it's out of scope for this chunk
