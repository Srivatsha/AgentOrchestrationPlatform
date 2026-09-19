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

## Findings fed back from implementation (Team Member: Nick Fury)

These surfaced only by actually running the slice end to end against real SQL Server and real HTTP endpoints — feed them into the chunks named below before those chunks start:

1. **`Microsoft.Azure.DurableTask.Core`'s async activity base class is `AsyncTaskActivity<TInput,TResult>`, not `TaskActivity<TInput,TResult>`.** The latter's `Execute`/`ExecuteAsync` pair leaves `Execute` (synchronous) as the abstract member you must implement; overriding `ExecuteAsync` alone on `TaskActivity<TInput,TResult>` fails to compile (CS0534). `AsyncTaskActivity<TInput,TResult>` makes `ExecuteAsync` the abstract member instead — that is the correct base class for any activity that does real async I/O. Relevant to `build-agent-runner-executor`, which will define many more activities.
2. **DI-constructed orchestrations need `DefaultObjectCreator<TaskOrchestration>`, not the `Type[]` overload.** `TaskHubWorker.AddTaskOrchestrations(Type[])` instantiates via a parameterless constructor, which breaks as soon as the orchestrator takes a constructor-injected dependency (here, `IGraphWalker`). Wrap the DI-resolved instance in `new DefaultObjectCreator<TaskOrchestration>(instance)` and pass that to the `ObjectCreator<TaskOrchestration>[]` overload instead — confirmed working (including matching the orchestration name/version the `TaskHubClient.CreateOrchestrationInstanceAsync(Type, ...)` call on the client side derives from the same concrete type). `TaskHubWorker.AddTaskActivities(TaskActivity[])` has no such problem — it accepts already-constructed instances directly.
3. **ASP.NET Core's Web API template default `<InvariantGlobalization>true</InvariantGlobalization>` is incompatible with `Microsoft.Data.SqlClient`** (pulled in transitively by `Microsoft.DurableTask.SqlServer`, and by any future EF Core/SQL Server usage). Opening a connection throws `CultureNotFoundException: Only the invariant culture is supported... en-US is an invalid culture identifier.` Any chunk whose Api project both (a) scaffolds from the Web API template and (b) talks to SQL Server directly or transitively — `build-web-api-gateway`, `build-workflow-registry`'s consumers, `build-data-model-migrations` if it ships a host — must remove or set this to `false`.
4. **GitHub's REST API (`api.github.com`) returns `403 Forbidden` for any request with no `User-Agent` header.** Not a DTF/SQL issue, but worth remembering for anyone reusing these two endpoints (`/zen`, `/octocat`) as cheap stable test targets in a later chunk (e.g. `build-agent-toolkit`'s HTTP connector contract tests): set a `User-Agent` on the named `HttpClient`.
5. **The SQL Server provider's abandoned-work-item lock timeout is on the order of ~90 seconds by default.** After killing the Runner mid-activity, the orphaned activity work item was not picked back up and re-dispatched by a freshly restarted Runner until roughly 90-100 seconds had elapsed (observed: killed at 15:03:20, re-dispatched at 15:05:23). This is expected DTF SQL provider behavior (a lock renewal grace period, not a bug), but any chunk documenting expected recovery-time SLAs after a Runner crash should account for it rather than assuming near-instant reassignment.

None of these required a design change to the interfaces already fixed in `component-technical-specification.md` §7/§10 — they are implementation-detail gotchas in the DTF Core/SQL Server package surface and the ASP.NET Core template defaults, not contract mismatches.
