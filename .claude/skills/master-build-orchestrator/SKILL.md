---
name: master-build-orchestrator
description: Master build plan for the .NET agentic orchestration platform — the dependency graph across all chunks, which can run in parallel, and how to dispatch them.
---

# Master Build Orchestrator

You are coordinating the build of the platform described in `planning/*`. Your job is sequencing and dispatch, not implementation — each unit of actual work lives in its own chunk skill under `.claude/skills/build-*/SKILL.md`. Read a chunk's `SKILL.md` before dispatching it; do not paraphrase it from memory.

## Ground truth

- `planning/orchestration-platform-blueprint.html` — what's missing and why, prioritized
- `planning/platform-flow-atlas.html` — architecture, sample workflow, run-state machine, persona flow
- `planning/component-technical-specification.md` — interfaces, SOLID rationale, per-component checklist (§1–§14 original scope; §§15–19 added 2026-10-02 for the orchestrator-console expansion — see Tier 4/4.5/5 below)
- `planning/data-model-specification.md` / `.html` — normalized schema, ER diagrams, data dictionary
- `CLAUDE.md`, `docs/platform-status.md`, `docs/implementation-log.md`, `docs/local-development.md` — what is actually implemented, how to run it, and the isolation recipe. Read these before exploring code (added 2026-11-07)

## Why tiers, not one big parallel fan-out

Fourteen components built fully in parallel with no shared foundation guarantees fourteen sets of assumptions that don't fit together. Tier 0 exists specifically to catch that before it's expensive. Do not skip it because the rest of this graph "looks parallelizable" — it only stays parallelizable if Tier 0 validates the seams first.

## Dependency graph

| Tier | Chunk | Depends on | Parallel with |
|---|---|---|---|
| 0 | `build-walking-skeleton` | nothing | — (run alone, first) |
| 1 | `build-data-model-migrations` | Tier 0 sign-off | other Tier 1 |
| 1 | `build-multitenancy-library` | Tier 0 sign-off | other Tier 1 |
| 1 | `build-observability-library` | Tier 0 sign-off | other Tier 1 |
| 1 | `build-devops-infrastructure` | Tier 0 sign-off | other Tier 1 |
| 2 | `build-workflow-registry` | Tier 1 | other Tier 2 |
| 2 | `build-credential-broker` | Tier 1 | other Tier 2 |
| 2 | `build-llm-gateway` | Tier 1 | other Tier 2 |
| 2 | `build-agent-toolkit` | Tier 1 | other Tier 2 |
| 2 | `build-approvals-hitl` | Tier 1 | other Tier 2 |
| 2 | `build-agent-harness` | Tier 1 (codes against `llm-gateway`/`agent-toolkit` interfaces, not their finished implementations) | other Tier 2 |
| 2 | `build-agent-runtime` | Tier 1 (codes against `credential-broker` interface) | other Tier 2 |
| 2 | `build-web-api-gateway` | Tier 1 (codes against `workflow-registry`/`approvals-hitl` interfaces) | other Tier 2 |
| 2.5 | `build-agent-runner-executor` | `workflow-registry`, `agent-harness`, `agent-toolkit`, `agent-runtime` substantially done, not just stubbed | none — this is the integration point |
| 3 | `build-console-ui` | `web-api-gateway` contract (an OpenAPI stub is enough to start) | `build-agent-studio-ui` |
| 3 | `build-agent-studio-ui` | `web-api-gateway` contract (an OpenAPI stub is enough to start) | `build-console-ui` |
| 4 | `build-projects-service` | Tier 1 (`data-model-migrations`, `multitenancy-library`) | other Tier 4 |
| 4 | `build-queues-service` | Tier 1 | other Tier 4 |
| 4 | `build-assets-service` | Tier 1, `build-credential-broker` (Tier 2, delegates to it for `Credential`-type assets) | other Tier 4 |
| 4 | `build-identity-access-service` | Tier 1 (`multitenancy-library` owns `tenancy.Roles`, which this extends) | other Tier 4 |
| 4.5 | `build-platform-dashboard` | all of Tier 4, plus `build-web-api-gateway`, `build-observability-library`, `build-agent-runtime` (Tier 1/2, already `Approved`) | none — reads across every Tier 4 schema, same integration-seam reasoning as Tier 2.5 |
| 5 | `build-console-orchestrator-modules` | Tier 4, `build-platform-dashboard`, `build-console-ui` (Tier 3, already `Approved` — this chunk extends the same app) | none |
| 5.5 | `build-run-operations` | `build-web-api-gateway`, `build-approvals-hitl`, `build-agent-runner-executor`, `build-console-ui` | none — touches the Gateway, Approvals, and Runner together |
| 6 | `build-run-status-sync` | `build-run-operations` | see the chunk |
| 6 | `build-execution-console` | `build-run-operations`, `build-run-status-sync`, `build-console-ui` | see the chunk |
| 6 | `build-approval-inbox-ui` | `build-run-operations`, `build-console-ui` | see the chunk |
| 6.5 | `build-release-console` | `build-execution-console`, `build-workflow-registry`, `build-agent-studio-ui`, `build-console-ui` | see the chunk |
| 8 | `build-studio-run-polish` | `build-release-console`, `build-execution-console` | see the chunk |
| 8 | `build-console-design-system` | `build-console-module-fixes`, `build-release-console`, `build-studio-run-polish`, `build-queue-operations`, `build-platform-dashboard` | see the chunk |
| 8 | `build-console-permission-gating` | `build-console-design-system`, `build-permission-enforcement` | see the chunk |
| 8 | `build-user-docs` | `build-console-design-system`, `build-console-permission-gating` | see the chunk |
| 8 | `build-tenant-switcher` | `build-console-design-system`, `build-permission-enforcement`, `build-identity-access-service` | see the chunk |
| 8 | `build-code-viewer` | `build-console-design-system`, `build-release-console` | see the chunk |
| 10 | `build-agent-catalog-hardening` | `build-agent-catalog` | see the chunk |
| 8.5 | `build-run-visualizer` | `build-console-design-system`, `build-execution-console`, `build-release-console`, `build-permission-enforcement` | see the chunk |
| 7 | `build-identity-provider` | `build-permission-enforcement`, `build-multitenancy-library`, `build-identity-access-service`, `build-devops-infrastructure` | none — changes how every authenticated request resolves |
| 7 | `build-permission-enforcement` | `build-run-operations`, `build-identity-access-service`, `build-web-api-gateway`, `build-workflow-registry` | see the chunk |
| 7 | `build-console-sign-in` | `build-identity-provider`, `build-console-ui` | see the chunk |
| 8 | `build-spec-reconciliation` | `build-data-model-migrations` | see the chunk |
| 8 | `build-console-module-fixes` | `build-spec-reconciliation`, `build-console-ui` | see the chunk |
| 8 | `build-tenant-guards` | `build-projects-service`, `build-queues-service`, `build-assets-service` | see the chunk |
| 8 | `build-queue-operations` | `build-spec-reconciliation`, `build-console-module-fixes`, `build-queues-service` | see the chunk |
| 8 | `build-project-scoping` | `build-spec-reconciliation`, `build-console-module-fixes`, `build-execution-console` | see the chunk |
| 8 | `build-console-module-tests` | `build-console-module-fixes`, `build-queue-operations`, `build-project-scoping` | see the chunk |
| 9 | `build-admin-users` | `build-permission-enforcement`, `build-identity-access-service`, `build-projects-service` | see the chunk |
| 9 | `build-audit-viewer` | `build-permission-enforcement`, `build-credential-broker`, `build-agent-runtime` | see the chunk |
| 9 | `build-tenant-settings` | `build-permission-enforcement`, `build-llm-gateway`, `build-workflow-registry` | see the chunk |
| 9 | `build-approval-routing` | `build-approval-inbox-ui` | see the chunk |
| 9 | `build-promotion-review` | `build-permission-enforcement`, `build-workflow-registry` | see the chunk |
| 10 | `build-agent-catalog` | `build-permission-enforcement`, `build-workflow-registry`, `build-agent-toolkit` | see the chunk |
| 10 | `build-agent-invoke` | `build-agent-catalog`, `build-agent-harness`, `build-llm-gateway`, `build-agent-toolkit`, `build-credential-broker`, `build-agent-runner-executor` | see the chunk |
| 10 | `build-library-console` | `build-agent-catalog`, `build-agent-invoke`, `build-console-ui`, `build-agent-studio-ui` | see the chunk |
| 11 | `build-operations-console` | `build-run-status-sync`, `build-execution-console`, `build-permission-enforcement`, `build-observability-library` | see the chunk |
| 11 | `build-reporting` | `build-platform-dashboard`, `build-run-status-sync`, `build-permission-enforcement` | see the chunk |
| 11 | `build-workflow-insights` | `build-execution-console`, `build-agent-studio-ui` | see the chunk |
| 11 | `build-queue-consumer` | `build-queue-operations`, `build-agent-runner-executor`, `build-workflow-registry` | see the chunk |
| 11 | `build-notifications` | `build-approval-inbox-ui`, `build-execution-console` | see the chunk |
| 12 | `build-connector-expansion` | `build-agent-toolkit`, `build-agent-runtime`, `build-credential-broker` | needs an owner decision first |
| 12 | `build-knowledge-store` | `build-agent-invoke` | needs an owner decision first |
| 12 | `build-deployment-target` | `build-devops-infrastructure` | needs an owner decision first |

**Added 2026-11-05.** Tiers 5.5 to 12 are the gap closure program; see `component-technical-specification.md` §23 and the order in `.claude/build-status.md`.

**Added 2026-10-02.** Net-new scope (orchestrator-console parity: Projects, Queues, Assets,
Personas/RBAC, a landing Dashboard — see `component-technical-specification.md` §§15–19), not a
correction to anything already built. No Tier 0–3 chunk's verdict is reopened by this addition.

## Naming & the agent roster

`.claude/agent-roster.json` is the live, machine-readable record of every named agent instance — separate from `.claude/build-status.md`, which is chunk-centric. The rule is simple: **whoever spawns an agent names it and registers it.** The Manager (or the PO) registers each Architect it spawns; the Architect registers each specialist it spawns, using the fixed role names below. Formerly a name was never the role itself (the role is the `type` field) — this is what lets a dashboard or a person tell two concurrent `middleware-api-agent` instances apart at a glance.

**Naming scheme: a fixed team, named by role and kind of work (owner decision, 2026-11-14).** The same names are reused on every chunk, so the roster stays readable without flattening different kinds of work into one name:

| Name | Agent type | Used for |
|---|---|---|
| **PO** | (coordinating session; `manager` if spawned) | Plans chunks, decides what is ready and how many run in parallel, briefs Architects, owns the ledger and the run order in `.claude/build-queue.json` (updated whenever the owner changes the order or a chunk is added; the dashboard Build Queue tab reads it), and the owner test guide in `.claude/test-guide.json` (add or update an entry at every merge and when a branch goes to the owner for testing: where, who to sign in as, steps, what they should see; the dashboard What to Test tab reads it), asks the owner before merges. Also the Manager role, formerly named Jarvis. |
| **Backend Architect** | `architect` | Chunks whose main work is services, data, orchestration, security or infrastructure |
| **Frontend Architect** | `architect` | Chunks whose main work is the Console, Studio or design system |
| **Security Architect** | `security-agent` (Opus) or `architect` (Opus) | Leads security. Runs chunks whose main work is security (identity, credentials, keys, tenant isolation, service trust). Owns network boundaries: trust zones, ingress and egress rules, and every host-to-host or outbound flow. On every security-relevant chunk run by another Architect, writes the threat model at pre-start and gives the final security sign-off, which the post-completion verdict needs. |
| **Backend Dev** | `middleware-api-agent` | APIs, services, Harness, Runner, LLM Gateway |
| **Data Dev** | `data-engineer-agent` | Schema, migrations, SQL, transactions |
| **UI Dev** | `ui-ux-ax-agent` | Console and Studio screens, design system |
| **DevOps Dev** | `devops-agent` | Containers, CI/CD, infrastructure as code, scripts, and network policies (ingress, egress, proxies) to the Security Architect's design |
| **Observability Dev** | `observability-monitoring-agent` | Telemetry, metrics, logging |
| **Security Engineer** | `security-agent` | Detailed code-level security review and security fixes, working to the Security Architect's threat model. On low-risk chunks (no auth, credential, key or tenancy change) the Security Engineer's review is enough. |
| **QA Engineer** | `qa-test-engineer-agent` | Test review: replay, concurrency, isolation |
| **Generalist Dev** | `team-member` | Only where the routing table says so |

- **Security-relevant** means the chunk changes authentication, authorization, credentials, keys, secrets, tenant or project isolation, service-to-service trust, or network boundaries (a new outbound destination, port, listener or host-to-host call). Such a chunk needs the Security Architect's sign-off; the Security Engineer's review alone does not close it.
- **Security depth is proportionate (owner, 2026-11-14).** The Architect picks one level at pre-start and records it in the ledger:
  - **None:** no security surface (UI only, docs, tests, refactors, reports). No Security Architect involvement; the Security Engineer reviews only if there is something to review.
  - **Threat note:** a small, contained security change, such as one new permission rule or one new endpoint. Half a page covering the risks, the controls and the tests that prove them. The Security Architect gives a quick sign-off.
  - **Full threat model:** identity, keys, credentials, secrets, tenant or project isolation, service trust or network boundaries. Trust boundaries, data flows and failure modes, with full sign-off.
- A chunk with both backend and Console work gets the Architect of its main area; the other area's Dev still builds its part.
- When the same name is active on two chunks at once, add the chunk's short tag in brackets: `Backend Dev (otel)`, `Backend Dev (hub)`.
- One roster entry per name per chunk; a re-dispatch, revision cycle or resume updates that entry instead of adding a new one.
- Entries from before 2026-11-14 keep their old hero names as history.

On spawning: add a `chunks[].assignedAgent` pointer and an `agents[]` entry (`name`, `type`, `chunk`, `presence: "Online"`, `status: "In Progress"`, `startedAt`). On that agent reporting back: set `presence: "Offline"` (it is no longer actively working, whatever the outcome) and update `status` (`Completed`, `Needs Revision`, `Blocked`, `Escalated`) and the corresponding `chunks[].status`, and bump `lastUpdated`. **Agents are never deleted from `agents[]`** — a named hero stays on the roster, `Offline`, once done; this is what lets the dashboard show a full team roster with presence, not just whoever's active right now. If the same name is later reassigned to a new task, flip it back to `Online` and update its `chunk`/`status`/`startedAt` in place rather than creating a duplicate entry.

`build-agent-dashboard` (a utility chunk, not part of Tier 0-3) renders this roster and the ledger together — see its own `SKILL.md` for what it displays.

**There is no untracked work in this repo — this applies to every dispatch, not just the formal Manager→Architect→specialist chain.** A real gap surfaced in practice: `build-console-orchestrator-modules` got real, sustained work (a top-level session fanning directly out into ad-hoc feature subagents — "Wave1: canvas interaction features" and similar) with **zero** `agent-roster.json` entry and no ledger row update, because that work never went through step 4 of either the Manager's or the Architect's dispatch procedure. The dashboard's live-activity feed (`.claude/session-activity.jsonl`, via the `Stop` hook) still recorded every one of those sessions' real tool calls — it watches every transcript in the project regardless of how the session was spawned — but with no name ever assigned, it could only label them `Session <id>`, and `build-status.md` kept reading "Not started" for a chunk that was, in reality, actively being built. That's a process gap, not a dashboard one, and it applies to **any** agent spawned to do real work here, by any session, through any path — not just the two roles this doc already names:
- Before spawning ANY subagent that will touch this project's files (fix a bug, add a feature, run a migration, write a test, anything) — whether it's dispatched through the formal chunk pre-start/post-completion ritual above, or ad-hoc for a reason this doc didn't anticipate — first make sure the chunk it's working on (or the closest existing chunk, or a new row you add for genuinely new scope) has a current `build-status.md` row and an `agent-roster.json` entry, name it per the scheme above, and instruct it, as its first action, to run `node .claude/tools/register-agent.js --name "<Name>" --chunk <chunk-id> --role <type>` (see that file's own header comment and `.claude/agents/architect.md` for the exact convention) — exactly like an Architect dispatching a specialist does.
- An ad-hoc fan-out that spawns several small feature-level subagents for the *same* chunk in the *same* work session (the "Wave1: ..." pattern) doesn't need a distinct hero name per feature slice — register **one** name for that chunk's specialist and have every subagent working under it register as that same name, the same way a single specialist's own internal tool calls are all one session's activity.
- If you're picking up unfinished or discovered-mid-stream work on a chunk that was never formally dispatched (exactly what happened here), register it retroactively the moment you notice — don't wait for a clean dispatch boundary. A late registration is still correct; a silent one is the actual failure mode.

## Specialist routing

The Architect doesn't spawn the generic `team-member` for every chunk — it routes to whichever specialist in `.claude/agents/` actually fits the work, and consults mandatory additional reviewers during post-completion regardless of who built it.

| Chunk | Primary specialist | Mandatory additional reviewer(s) |
|---|---|---|
| `build-walking-skeleton` | `team-member` (generic — cross-cutting seed, no single specialty owns it) | — |
| `build-data-model-migrations` | `data-engineer-agent` | — |
| `build-multitenancy-library` | `data-engineer-agent` | `security-agent` |
| `build-observability-library` | `observability-monitoring-agent` | — |
| `build-devops-infrastructure` | `devops-agent` | `security-agent` |
| `build-workflow-registry` | `data-engineer-agent` | — |
| `build-credential-broker` | `security-agent` | `data-engineer-agent` |
| `build-llm-gateway` | `middleware-api-agent` | `security-agent` |
| `build-agent-toolkit` | `middleware-api-agent` | `security-agent` |
| `build-approvals-hitl` | `data-engineer-agent` | `qa-test-engineer-agent` |
| `build-agent-harness` | `middleware-api-agent` | `qa-test-engineer-agent` |
| `build-agent-runtime` | `security-agent` | `middleware-api-agent` |
| `build-web-api-gateway` | `middleware-api-agent` | `security-agent` |
| `build-agent-runner-executor` | `middleware-api-agent` | `data-engineer-agent`, `qa-test-engineer-agent` |
| `build-console-ui` | `ui-ux-ax-agent` | — |
| `build-agent-studio-ui` | `ui-ux-ax-agent` | — |
| `build-agent-dashboard` (utility) | `ui-ux-ax-agent` | — |
| `build-projects-service` | `data-engineer-agent` | `security-agent` (cross-tenant project-id probing) |
| `build-queues-service` | `data-engineer-agent` | `qa-test-engineer-agent` (claim-race concurrency) |
| `build-assets-service` | `middleware-api-agent` | `security-agent` (delegates to Credential Broker) |
| `build-identity-access-service` | `data-engineer-agent` | `security-agent` (authorization-correctness is the entire point of this chunk) |
| `build-platform-dashboard` | `middleware-api-agent` | `observability-monitoring-agent` (rolls up `CostLedger`/telemetry) |
| `build-console-orchestrator-modules` | `ui-ux-ax-agent` | — |
| `build-run-operations` | `middleware-api-agent` | `security-agent` (Approvals authentication, credential cleanup), `qa-test-engineer-agent` (cancel races, replay, double-resolve) |
| `build-identity-provider` | `middleware-api-agent` | `security-agent`, `qa-test-engineer-agent` (provider-switch and fail-closed tests) |
| `build-agent-catalog` | `middleware-api-agent` | `security-agent` |
| `build-run-status-sync` | `middleware-api-agent` | `data-engineer-agent`, `qa-test-engineer-agent` (replay) |
| `build-execution-console` | `ui-ux-ax-agent` | — |
| `build-approval-inbox-ui` | `ui-ux-ax-agent` | — |
| `build-studio-run-polish` | `ui-ux-ax-agent` | — |
| `build-console-design-system` | `ui-ux-ax-agent` | — |
| `build-console-permission-gating` | `ui-ux-ax-agent` | — |
| `build-user-docs` | `ui-ux-ax-agent` | — |
| `build-tenant-switcher` | `ui-ux-ax-agent` | `middleware-api-agent` for the Gateway endpoints; `security-agent` reviewer |
| `build-code-viewer` | `ui-ux-ax-agent` | — |
| `build-agent-catalog-hardening` | `middleware-api-agent` | `security-agent` |
| `build-run-visualizer` | `ui-ux-ax-agent` | `middleware-api-agent` only if a graph read route is needed |
| `build-release-console` | `ui-ux-ax-agent` | `middleware-api-agent` builds the Registry overview endpoint |
| `build-permission-enforcement` | `middleware-api-agent` | `security-agent`, `qa-test-engineer-agent` |
| `build-console-sign-in` | `ui-ux-ax-agent` | `security-agent` |
| `build-spec-reconciliation` | `team-member` | — |
| `build-console-module-fixes` | `ui-ux-ax-agent` | — |
| `build-tenant-guards` | `middleware-api-agent` | `security-agent` |
| `build-queue-operations` | `ui-ux-ax-agent` | `qa-test-engineer-agent` (re-queue races) |
| `build-project-scoping` | `ui-ux-ax-agent` | — |
| `build-console-module-tests` | `ui-ux-ax-agent` | `qa-test-engineer-agent` |
| `build-admin-users` | `ui-ux-ax-agent` | `security-agent` |
| `build-audit-viewer` | `middleware-api-agent` | `security-agent` |
| `build-tenant-settings` | `middleware-api-agent` | `security-agent` |
| `build-approval-routing` | `data-engineer-agent` | `qa-test-engineer-agent` |
| `build-promotion-review` | `data-engineer-agent` | `security-agent` |
| `build-agent-invoke` | `middleware-api-agent` | `security-agent`, `qa-test-engineer-agent` |
| `build-library-console` | `ui-ux-ax-agent` | — |
| `build-operations-console` | `observability-monitoring-agent` | `security-agent` (network isolation) |
| `build-reporting` | `middleware-api-agent` | `observability-monitoring-agent` |
| `build-workflow-insights` | `ui-ux-ax-agent` | — |
| `build-queue-consumer` | `middleware-api-agent` | `qa-test-engineer-agent` |
| `build-notifications` | `ui-ux-ax-agent` | — |
| `build-connector-expansion` | `middleware-api-agent` | `security-agent` |
| `build-knowledge-store` | `data-engineer-agent` | `security-agent` |
| `build-deployment-target` | `devops-agent` | `security-agent` |

A mandatory reviewer's sign-off is required before the Architect can mark a chunk `Post-Completion: Approved` — a blocking finding from a reviewer is handled exactly like an Architect-found gap: a `Needs Revision` cycle back to the primary specialist, counted against the same 3-cycle cap.

## Dispatch procedure

Dispatch is executed by three roles defined in `.claude/agents/`, not ad hoc: **Manager** (`manager.md`) decides which chunks are ready and how many run in parallel; **Architect** (`architect.md`) gates each chunk before it starts and after it's reported done; **Team Member** (`team-member.md`) implements exactly one chunk, only once the Architect has approved it. Their shared state lives in `.claude/build-status.md` — that ledger, not this file, is the live record of what's actually done.

1. Run Tier 0 alone, through the same Manager → Architect → Team Member chain. Do not proceed until it's `Post-Completion: Approved` in the ledger — Tier 0 exists to falsify wrong assumptions in the specs while they're still cheap to fix. If it surfaces a contract mismatch, fix the relevant chunk `SKILL.md` (or the source spec it points to) before moving on.
2. For each subsequent tier, invoke the Manager agent. It computes the ready set from the ledger, spawns one Architect (pre-start) per ready chunk in parallel, and each Architect that approves spawns its own Team Member. Wait for the whole tier to reach `Post-Completion: Approved` (or `Escalated`) before the Manager moves to the next tier.
3. Tier 2 chunks that depend on another Tier 2 chunk's *interface* (not its implementation) should code against the interface signatures already fixed in `component-technical-specification.md` — that's precisely why those interfaces were specified in full. Do not block on another Tier 2 chunk finishing to start one that only needs its contract.
4. `build-agent-runner-executor` is the exception: it's the seam where the graph interpreter actually calls Harness, Toolkit, and Runtime for real. Don't start it until those three show `Post-Completion: Approved` in the ledger, and expect it to surface integration bugs the interface-level work couldn't catch.
5. `build-platform-dashboard` (Tier 4.5) is the second such seam: it's the first thing in the platform reading across Projects/Queues/Assets/RBAC plus the pre-existing Runs/Approvals/CostLedger data in one place. Don't start it until all four Tier 4 chunks are `Approved` — unlike Tier 2's interface-only parallelism, a read-aggregator genuinely needs the real schemas to query against, not just their contracts.

6. **Status docs (added 2026-11-07):** every chunk, before its post-completion review, updates its component section in `docs/platform-status.md` and adds a dated entry to `docs/implementation-log.md`. The Architect checks this (`architect.md` step 6b). Whoever merges to `master` makes sure the merge commit is reflected there.

## Speed rules (owner, 2026-11-20: "yes agree with all")
These override slower defaults above wherever they conflict.
1. **Small chunks.** A chunk has 1 to 3 deliverables. A brief with more is split into parts that are reviewed and merged one at a time.
2. **Full suites once, before merge** (owner: "cannot run full tests, everytime, one time before merge and revision fix if needed"). Builders, reviewers and the Architect run only the suites and test classes their change touches. The full AgentRunner suite and the other long suites run **once, at merge time** (by the coordinator in the merge worktree), and again only if a fix is needed after that run. This overrides the older "run the full AgentRunner suite before merging" wording in CLAUDE.md for chunk work: it is still run before merge, exactly once. A failure that passes alone is re-run alone once and reported with both results.
3. **Review depth matched to risk.** A full Security Engineer review (threat model, re-review by the finder) only for chunks touching credentials, secrets, permissions, membership, service tokens, data access to customer systems or external network calls. UI-only, docs and test-only chunks get the Architect plus the QA Engineer. Other chunks get the Architect plus the one reviewer whose area the chunk touches.
4. **Fix load-sensitive tests at the source** (chunk `build-test-stability`) instead of re-running them.
5. **At most two heavy chunks at once** (anything that runs the full AgentRunner or WebApiGateway suites). A Console-only chunk may be the third.
6. **Models.** Opus for Architects and for every specialist on a security chunk (rule 3). Sonnet for builders, QA and UI work on other chunks.
7. **Paperwork at start and end.** Ledger and roster updated when the chunk starts, when a review verdict is reached and when it ends; status docs and implementation log once, before the final report.
8. **One shared test database,** `AgentPlatformOwnerTest` (owner rule): never create, recreate or drop databases.

## Definition of overall done

- [ ] Every chunk's own Definition of Done is satisfied (see its `SKILL.md`)
- [ ] The walking-skeleton path from Tier 0 still passes end to end against the now-fully-built components, not just the original stubs
- [ ] Every open tooling decision flagged in a chunk (message bus, object store, identity provider, Arize vs. Phoenix) has been made explicitly, not defaulted silently
- [ ] Cross-chunk boundaries hold: no chunk reaches into another's schema, service, or credential path directly (grep-checkable against the "Do not" list in each chunk)
