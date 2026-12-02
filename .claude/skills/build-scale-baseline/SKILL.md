---
name: build-scale-baseline
description: Tier 10 (owner, 2026-11-30, re-scoped) - scale quick fixes that help on one machine or many - async NLog targets, configurable Runner work-item concurrency, and a parsed-output cache for bindings during replay. The load test and the audit-scaling ADR move to a later chunk after multi-machine runs (ADR 0005).
---
<!-- File: SKILL.md. Build brief for the scale baseline chunk. Owner asked "how will this scale" on 2026-11-30; the coordinator found four bottlenecks in code and the owner approved this brief. -->

# Build: scale baseline, part 1 (quick fixes)

**Re-scoped by the owner, 2026-11-30:** this chunk does items 1 to 3 only. Items 4 (load test) and 5 (audit scaling ADR, to be written) move to **part 2**, scheduled right after the multi-machine work (ADR 0005), so the numbers reflect several Runners, run pinning and slot release. Part 2 also answers, with measured numbers, whether and how to split databases (see Deployment topology below). No database split now.

## Why
Nothing has been load-tested. The code shows four likely bottlenecks, in order of impact:
1. **NLog targets are synchronous.** No `nlog.config` in the three hosts uses async targets, so every log line blocks its thread. The coloured console target is the slowest.
2. **The Runner's Durable Task concurrency is not set.** No code sets the number of concurrent orchestration or activity work items, so Durable Task's CPU-count defaults apply. That is wrong for I/O-bound agent steps that wait on models.
3. **The audit trail is one global hash chain** under one `sp_getapplock`. `docs/audit.md` estimates a few hundred appends per second, and run starts, credential leases and approvals all write to it.
4. **Bindings re-parse a step's whole node output per reference, inside orchestration, on every replay,** and never dispose the `JsonDocument`. This was found by the Calculate step reviewers, and `docs/implementation-log.md` has the follow-up. Long runs with big loops pay the cost repeatedly.
Already fine: OpenTelemetry uses the OTLP exporter, which batches in the background by default (confirm in the load test), all step I/O is async, and paused runs cost only rows.

## Scope
1. **Async NLog.**
   - In every host's `nlog.config` (Platform API, Agent Runner Worker, Credential Broker), set `async="true"` on the targets, or use `AsyncWrapper`, with a bounded queue (`queueLimit`) and `overflowAction="Discard"` for the general and file targets.
   - **Audit-adjacent targets must never drop silently.** Check what each target carries. The audit trail itself is `IAuditWriter` to SQL, not NLog, but any NLog target the audit or security catalogue relies on uses `Block`, with the reason in a comment.
   - Console output in Development only. Production configuration has no console target.
   - Flush on shutdown (`LogManager.Shutdown`) in each host.
   - Test that a burst of log calls neither blocks nor loses the required lines.
2. **Configurable Runner concurrency.**
   - Settings `AgentRunner:Orchestration:MaxConcurrentOrchestrations` and `AgentRunner:Orchestration:MaxConcurrentActivities`, applied to the DurableTask.SqlServer orchestration service options in the Runner Worker host.
   - Defaults sized for I/O-bound work, for example activities at 8× the CPU count, capped at 256, and orchestrations at 4× the CPU count. Document the defaults.
   - Values are validated at start-up, and an out-of-range value refuses to start with a plain message.
   - Log the effective values at start-up.
3. **Parsed-output cache for bindings.**
   - Within one node-binding resolution, and across the references in one step, parse each node output once and reuse it.
   - Dispose every `JsonDocument`.
   - It must stay deterministic and replay-safe: a pure function of the recorded history, with no shared mutable state across orchestrations.
   - Measure before and after on a 64-reference Calculate step and on a For Each with 200 items.
4. **Load test harness** in `tests/AgentPlatform.LoadTests`, a console runner or xUnit with an explicit opt-in. It is never part of normal suites.
   - Runs against OwnerTest using the fixed tenants (Test Main), with `tst-` names, cleaning up after itself.
   - A **fake model** behind the LLM Gateway's provider seam: fixed latency, configurable per run (for example 800 ms), returning a canned tool call and then a final answer. No real provider keys and no cost.
   - A **fake tool** with fixed latency through the normal tool path, so credential leases and audit records happen for real.
   - Scenarios:
     - **(a)** 200 concurrent runs of a 6-step deterministic workflow;
     - **(b)** 50 concurrent agent runs, each with 3 tool calls;
     - **(c)** 1 run with a For Each over 500 items;
     - **(d)** 500 queue items through a Queue trigger at maxConcurrency 20.
   - Measures: runs per minute, step latency p50/p95/p99, the time a step waits for a worker, SQL CPU and waits (read-only DMVs filtered to `DB_ID()`; never the owner's database), audit append latency and chain lock wait time, history size per run, and Runner CPU and memory.
   - Output: a markdown or JSON report in the run folder, plus one line per scenario in `docs/performance-baseline.md`.
   - **Before and after:** run on master first (the baseline), then with items 1–3, and record both.
   - Use one Runner. If time allows, two Runner processes on the same machine for a deterministic-only scenario. Browser steps are excluded, because ADR 0005 run pinning is not built yet.
5. **Audit scaling ADR proposal** (`docs/architecture/decisions/0008-audit-scaling.md`, Proposed, not Accepted):
   - From the measured chain wait and append rate, compare: keep one chain (with numbers); batch appends under one lock; per-tenant chains plus a system chain for tenantless events; an async append through a durable SQL outbox with a single chain writer.
   - For each option give the tamper-evidence, ordering, verification, grant-fails-closed and owner-rule (every security action audited) consequences, and a recommendation.
   - **No audit behaviour change in this chunk.** The owner decides.

## Out of scope
- Changing audit behaviour.
- ADR 0005 machines and run pinning.
- Splitting the database.
- Horizontal Platform API scaling.
- Real provider calls.

## Rules
- Follow CLAUDE.md: OwnerTest only, the fixed test data, NLog only, header and doc comments with "Steps:", no AI mention in commits, never push or merge.
- Orchestration changes stay replay-safe. The full AgentRunner suite runs at merge.
- **The load test must not run while merge suites or the owner's side-port app are under test.** Coordinate with the coordinator, and stop the side-port services only with the coordinator's agreement.
- DMV queries are read-only and filtered to `DB_ID()`.
- Isolation recipe: worktree `C:\wt\perf`, branch `feat/scale-baseline`, ports 70xx.
- Reviews: Observability Dev for logging and metrics (the observability-monitoring-agent), QA mandatory (measurement validity, harness repeatability), Security for the NLog drop policy and the fake provider seam (must be impossible to enable outside tests).

## Deployment topology (for part 2 and enterprise installs)
Connection strings are already separate per area (`DurableTaskSqlServer`, `CredentialBrokerDatabase`, `Gateway`, `AgentRunner`, `ApprovalsHitl`, `WorkflowRegistry`, `Tenancy`, `AssetsDatabase`), so areas can move to their own databases by configuration. The likely enterprise layout: Platform database (business state that must commit together: registry, tenancy, projects, approvals, queues, connectors, run history), Orchestration store (Durable Task history, high churn, short retention), Audit database (append-only, long retention, separate administrators; needs the audit outbox (audit scaling ADR, to be written) first because audit records commit in the same transaction as the action today), Credential Broker database (its own trust zone), optional readable replica for dashboards and reporting, optional dedicated database for a large tenant. Part 2 measures which of these are needed.

## Definition of done (part 1)
- Async NLog in all three hosts, with tests.
- Concurrency settings with validation and a start-up log line.
- The binding cache, with replay tests and a measured gain.
- A short before/after measurement of the binding cache (unit-level timing is enough).
- Status docs and the implementation log updated.
