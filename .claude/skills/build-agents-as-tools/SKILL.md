---
name: build-agents-as-tools
description: Queue step 17.1b (ADR 0007 section 5, owner answers 2026-11-28; mockup https://claude.ai/artifact/GRp3edKid9LxUSW9LmMZUK tabs 2 and 3) - a lead agent version pins published agent versions it may call; the Harness offers each as a tool built from the callee's typed contract; calls run through the one tool-calling path with the same caps, depth 3 hard maximum, cycles refused, limits shared with the caller (not reset); every call recorded in execution.RunAgentCalls and audited; the run page shows a sub-steps tree for every agent step. Two parts, built and tested one after the other - 17.1b-1 back end, 17.1b-2 screens.
---
<!-- File: SKILL.md. Build brief for queue step 17.1b, written 2026-12-03 against master d581f6e9 (Router step 17.1a merged as d7af89ff). Mockup approved 2026-12-03. Needs the owner's go-ahead on the pre-start summary before it starts. -->

# Build: Agents as tools, and the run-page sub-steps tree (17.1b)

## Read first
- `docs/architecture/decisions/0007-guarded-agentic-orchestration.md`: sections 3 (Kind), 5 (agents as tools), 8 (RunAgentCalls), 9 (T5, T6), 11.1 (owner answers: **depth 3 is the hard maximum**).
- Mockup https://claude.ai/artifact/GRp3edKid9LxUSW9LmMZUK: tab 2 (Agent Hub, "Another agent"), tab 3 (run page sub-steps tree and refusals).
- The one tool-calling path:
  - `src/AgentHarness/.../Interfaces/IToolBinding.cs` and `IToolInvoker.cs`;
  - `src/AgentHarness/.../Dtos/HarnessAgentOptions.cs` (MaxIterations, MaxToolCallsPerResponse, MaxToolCallsPerRun, ResultSubmission);
  - `src/AgentRunner/.../AgentInvoke/PinnedToolBinding.cs` (the allow-list and dispatcher; the only path from a model's tool call to anything).
- Capabilities in runs (17b): how declared capability actions are offered next to pinned tools, and the project link gate. Agents become a third entry in the same offer.
- Tool pins and limits: `agents.AgentVersionTools` (0033), `agents.AgentVersionCapabilities` (0082), `CatalogModels.cs` (MaxToolCallsPerResponse, MaxToolCallsPerNode), `CatalogPorts.cs` `ToolCallLimits` (tenant maximums).
- Typed contracts (ADR 0002): input and output schemas on agent versions; `submit_result` with one repair.
- `AgentInvokeNodeExecutor` and `AgentRouterNodeExecutor` (17.1a): how a pinned agent version is run inside an activity, with the project's credentials, assets and model key (build-agent-sharing rule).
- Run page: the agent step's details today (tokens, cost, tool calls) from `execution.NodeExecutionLog`, and the Router "Took" box.
- CLAUDE.md, `.claude/agent-working-rules.md`, and the audit rules in `docs/audit.md`.

## What the owner wants
1. **A lead agent can call other published agents, like tools.**
   - In Agent Hub, a draft agent version adds "Another agent" to its tools. Only published versions of agents that have both an input and an output schema are offered. Pinning is by version, never "latest".
   - The callee's contract becomes the tool's fields. The caller cannot edit them.
2. **One calling path.** A delegated call goes through the same Harness tool path and the same Runner dispatcher as a tool. No second gate, no second dispatcher.
3. **Limits (owner):**
   - **Depth:** at most **3** levels below the workflow step. This is a hard maximum. A tenant setting may lower it (1 to 3), never raise it.
   - **Cycles:** the chain of (agent id, version) is carried in the call. A call that repeats an entry already in the chain is refused with `DELEGATION_CYCLE`, before the callee runs.
   - **Not reset:** a delegated call counts as one tool call of the caller. The callee's own model turns and tool calls spend from the **same per-step allowance** as the caller (one shared counter for the whole tree), and the callee can never be given more than is left. The tenant token budget in the LLM Gateway stays in force. See Decision 1 below.
   - **Same caps:** the per-response and per-step caps and the tenant maximums apply to agent calls exactly as to tool calls.
4. **Record and show everything.**
   - `execution.RunAgentCalls`: one row per delegated call (and one for the step's top agent, so the tree has a root).
   - The run page shows a **sub-steps tree** under every agent step, and under the Router step: model turns, tool and capability calls, called agents (name, version, depth, outcome, tokens, cost, duration) with their own nested steps, and refused calls with the rule ("Refused: DELEGATION_CYCLE", "Refused: depth limit 3", "Refused: not pinned").
5. **Kind (ADR 0007 section 3).** Agent versions get a Kind. Only **Reasoning** exists now. Deterministic and External are listed but unavailable (17.2 and later).

## Owner decisions 2026-12-03 (ADR 0007 amendment A2)
- **Option A: one A2A-shaped agent-call contract, owned by Swyft, with an adapter per transport.** The model always sees one tool per pinned agent. Behind it, every agent call, local or outside, uses the same contract:
  - **Agent Card shape:** name, version, kind, skills (description), input schema, output schema. It is built from the published version, and it is also the tool's schema.
  - **Task states:** submitted, working, input-required, completed, failed, canceled, plus Swyft's `refused` for gate refusals. In this version only working, completed, failed and refused occur.
  - **Result parts:** a data part (the validated output) and an optional text part (a short summary).
  - **Transport adapters:** **Local** (in-process, built now) and **A2A** (HTTP to an outside agent, step 17.2, not built now). The contract types live in Application and know nothing about HTTP or any A2A library. No A2A or MCP package is added in this chunk.
- **Read-only delegation until zones (17.3).** A called agent may only read and decide. Publish refuses a delegate pin when the callee version (or any agent it can reach through its own delegates) has a write tool or capability, or any step that can ask a person. Writes and approvals stay as workflow steps. Reason: a retried step reruns the whole tree, so a write would repeat.
- **For 17.3, recorded here so it is not lost:** when a sub-agent inside a zone asks a person and the person rejects, the rejection goes back to the lead agent as the sub-agent's answer (the lead must take a fallback). The run is not cancelled. Workflow approval steps keep ending the run `Cancelled` (§23).
- **Wording:** the Console says "Agents this agent may call" (not "Another agent as a tool").

## Design (agreed shape; the builders confirm against the code)
- **Where the callee runs.** Inside the caller's activity, as a nested Harness request through the dispatcher. The whole tree is one activity, so DTF records only its result. **No orchestration change and no orchestration version bump.** Replay never calls a model again. Prove this with a counted replay test, like the Router's.
- **The callee runs with the run's project** (credentials, assets, model key, connection links), exactly as `agent.invoke` does. A callee never gets the caller's credentials or scopes that the project lacks.
- **The tool offer.** The binding for a version = pinned tools + declared capabilities + pinned delegate agents. Each delegate entry hands a contract request to the transport adapter chosen by the callee's Kind (Reasoning: Local). An adapter for every Available Kind is checked at startup (the `HasRuntime` pattern). The tool name of a delegate is generated from the binding, not from the model. A model-supplied name that is not in the binding is refused as today.
- **Callee input** is validated against the callee's input schema before it runs (`AGENT_INPUT_MISMATCH` refusal recorded, the caller sees a tool error). **Callee output** is its validated `submit_result`. It goes back to the caller as the tool result, shortened by the existing tool-result window.
- **Timeouts.** A nested tree runs inside one activity, so the step's timeout covers the whole tree. A callee that times out returns a tool error to the caller; it does not fail the run by itself.
- **Kind** comes from a seeded `ref.AgentKinds` table (code, label, available flag), not a C# or TypeScript list. The code keeps only the Reasoning runtime, plus a check that every Available row has a runtime (the `HasRuntime` pattern).
- **Depth limit** is a tenant setting with a seeded default of 3. The hard maximum 3 is enforced in code and at save (a setting above 3 is refused).

## Part 1 - 17.1b-1 back end (build, review, owner test, merge)
**Migration** (next free number when you finish; the last is 0085):
- `ref.AgentKinds` (seed Reasoning Available; Deterministic, External not available).
- `agents.AgentVersions.Kind` (NOT NULL, default Reasoning, FK to the ref table). The published-immutable trigger also freezes it.
- `agents.AgentVersionDelegates` (AgentVersionId, DelegateAgentVersionId; PK both). Refuse self-pins. Frozen with the version, like tool pins.
- `execution.RunAgentCalls`: RunId, NodeId, CallId, ParentCallId (null for the root), TenantId, ProjectId, AgentId, AgentVersionId, Kind, Depth, State (the contract task states, from a seeded `ref.AgentCallStates` table; TimedOut is `failed` with RefusalCode `TIMED_OUT`), RefusalCode, InputTokens, OutputTokens, Cost, StartedAt, EndedAt. Indexed by run. Written through the Runner's existing SQL path, with the terminal-status guard pattern. Never store prompts, inputs, outputs or secrets in this table.
- The tenant setting for the depth limit (in the existing tenant settings data).

**Catalog (AgentCatalog):**
- Save and publish rules for delegates: the callee version must be Published, not archived, in the same tenant and reachable by the caller's scope rules (build-agent-sharing), with both schemas. Self-pins are refused. **Read-only rule:** refused with `DELEGATE_NOT_READ_ONLY` when the callee, or any agent reachable through its delegates, has a write tool or capability (write operations are already known from 17a's second-person-publish rule) or anything that can ask a person. A pin graph that already holds a cycle among published versions is refused at publish (`DELEGATION_CYCLE`). The run-time check stays the real guard.
- Routes to list, add and remove a draft version's delegates, and to list "agents that can be called" for the picker. The routes return the callee's contract fields.
- Second-person publish is unchanged. A published version's delegates are visible in its version view.

**Runner and Harness:**
- The delegate entries in the binding: depth, chain and shared-allowance checks, then the nested run. Refusals (`DELEGATION_CYCLE`, `DELEGATION_DEPTH`, `NOT_PINNED`, `AGENT_INPUT_MISMATCH`, `BUDGET_EXHAUSTED`) come back to the caller as tool errors and are recorded.
- Write `RunAgentCalls` rows. Put the tree summary into the step's recorded output so the run page can show it (sizes capped).

**Audit and telemetry:**
- Audit event `agent.delegated` (granted and refused), with attributes caller agent and version, callee agent and version, kind, depth, outcome and refusal code. New event type only; the audit table is unchanged.
- Telemetry attributes `agentKind` and `delegationDepth` (names in `TelemetryAttributeNames`). No prompts, run ids or inputs in spans or labels.

**Tests (OwnerTest, fixed test data, Test Main with `tst-` names):**
- Unit: the read-only rule (a callee with a write capability, or reaching one through its own delegate, is refused at save and publish); the Agent Card is built from the version and matches the tool schema; every Available Kind has an adapter.
- Unit: chain and cycle (A to B to A refused; A to B to C to D refused at depth 4; A calling B twice is allowed, since a repeat call is not a cycle); the shared allowance runs out across the tree; a self-pin is refused; a callee without schemas is refused; Kind ref rows have runtimes.
- Integration with a scripted provider: lead calls callee, callee calls a tool, the result returns; refusals recorded; `RunAgentCalls` rows correct; audit written for granted and refused calls.
- Real-DTF: a counted replay test (no model call on replay); a callee timeout gives the caller a tool error.
- `PreChangeHistoryReplayTests` still pass. Graphs without delegates issue exactly the same commands.
- **Suites at merge:** AgentCatalog, AgentHarness, WorkflowRegistry, Audit, the **full AgentRunner suite** (Runner change), and the Gateway node-type tests.
- **Reviews:** Security (allow-list, cycles, depth, credentials stay the run project's, no secrets in records) and QA (replay, shared allowance, refusals). At most 2 revision cycles.

## Part 2 - 17.1b-2 screens (owner 2026-12-03: start now on the same branch; the owner tests Parts 1 and 2 together before one merge)
- **Same branch** `feat/agents-as-tools`, worktree `C:/wt/agtools` (Part 1 is unmerged; fixes go on the pending branch). Ports 75xx; Console dev server, if needed, on 7573 (never 5173-5180).
- **Kind labels from data:** migration 0087 (on the branch, applied to OwnerTest) added `ref.AgentKinds.ShortLabel`. Extend the kind reader and expose kinds (code, shortLabel, label, isAvailable) on a read route; screens show the chip `shortLabel` and the full `label`, list only available kinds in choices, and never print a kind code or the word "Reasoning".
- **Follow-up N1 from the Part 1 security review:** a callee that cannot be verified at run time gets its own refusal code (for example `DELEGATE_UNVERIFIED`) instead of `DELEGATE_NOT_READ_ONLY`; still fails closed; audit reason matches; test it.
- **Studio agent step (mockup screen 4):** a read-only "Can call" list from the pinned version's delegates. The unlinked-connection warning in the mockup belongs to External agents (17.2); do not build it now.
- **Tenant setting (mockup screen 6):** the call-depth control (1 to 3) on the existing tenant settings screen, tenant admin only, using `PUT /api/v1/agents/settings/delegation`. Show other settings only if they already exist.
- **Mockup first.** Tabs 2 and 3 of the mockup above are approved. The full screen set (owner asked for mockups for all UI, 2026-12-03) is https://claude.ai/artifact/RVQHxu75LdYVkysud32VYV screens 2-6: Agent Hub Kind chip and filter, "Agents this agent may call", the Studio agent step "Can call" list with the unlinked-connection warning, the run-page sub-steps tree, and the call-depth tenant setting. Build to the owner-approved version.
- **Agent Hub, agent version editor, "Capabilities and tools":** a section "Agents this agent may call" (mockup tab 2 said "Another agent"; the owner's wording wins). Agents refused by the read-only rule are shown greyed with the reason. The picker lists only callable published versions, from the route. The pinned callee shows its fields read-only, a Kind badge, and "Counts toward the tool-call limit, at most 3 levels deep, shares the limit".
- **Run page, kept minimal (owner 2026-12-03, "should not have too much text, infer the context"):** follow slide 8 of https://claude.ai/artifact/TYBXggid3K1G2PxSqrLNaK, not tab 3 of the older mockup. One short line per item, collapsed by default: the name, a small kind chip ("agent"), a status chip (a tick, or a short blocked chip: Not allowed, Loop blocked, Too deep, Limit reached), and the duration. No sentences, no "Called agent:" or "Model turn" prefixes, and no tokens, depth or codes on the line. Input, result, tokens, cost and the full reason open on click or hover. Model turns stay hidden unless the user expands the details.
- **Run page (details):** the sub-steps tree under every agent step and the Router step. Nested agents expand, refusals in plain words, tokens and cost per node. Text is shown as plain text, shortened and cleaned (the Router's reason-cleaning rules).
- Help pages: Agent Hub (calling other agents) and Runs (reading the sub-steps tree).
- **Tests:** vitest for the chooser, the picker (route-driven, no fixed lists), the read-only fields, the tree (nesting, refusals, fallback wording), and `npm run build`. Console suite at merge. Review: QA (and Security only if the tree shows anything new from the server).

## Out of scope
- Deterministic and External kinds (17.2 and later): only the Kind column and ref rows now.
- The A2A transport adapter, Agent Card publishing over HTTP, and any A2A or MCP library (17.2 and later).
- Writes or approvals inside a delegated tree (17.3, durable tasks).
- Autonomy zones, zone budgets, ask-a-person and the live delegation view with budget bars (step 17.3).
- Delegates on the Router's own agent: the Router keeps "only `submit_result`" (17.1a rule, unchanged).
- A per-run cost budget in currency: not built. Decision 1 explains the shared allowance used instead.

## Decisions for the owner (asked in the pre-start summary; contract and read-only rule decided 2026-12-03, see above)
1. **What "budget inherited" means today.** No per-run money budget exists. The proposal is that the whole tree shares the step's allowance (model turns and tool calls), and the tenant token budget stays in force. A money budget comes with zones (17.3).
2. **Delegates on a Router's agent:** not allowed (proposed). The Router stays one quick decision.
3. **Split into two parts** (back end, then screens), each tested by you before the next. Proposed, per the small-chunk rule.

## Kind labels (owner, 2026-12-03)
Kind codes stay internal (`Reasoning`, `Deterministic`, `External` in `ref.AgentKinds.KindCode`). Screens show only the label from data:
- Reasoning: chip **AI**, full name **In-house AI agent**
- Deterministic: chip **Deterministic**, full name **In-house deterministic agent** (hidden while not available)
- External: chip **External**, full name **External agent**

The screen never shows the word "Reasoning". `ref.AgentKinds` carries both labels (a short chip label and a full name). The seed change goes on the pending 17.1b branch before it merges.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only; apply the migration with the migration tool and `--connection-string` to OwnerTest; never create or drop a database;
  - header and doc comments with "Steps:"; NLog only;
  - audit through `IAuditWriter`; no hard-coded growable lists (Kind is data);
  - project access through `IProjectAccessPolicy`;
  - no AI mention and no Co-Authored-By in commits; never push, never merge;
  - no hand-written DML or DDL outside migrations.
- If a tool call is refused, stop and report it.
- **Isolation:**
  - worktree `C:\wt\agtools`, branch `feat/agents-as-tools` from master (Part 2 continues on the same branch, owner 2026-12-03);
  - ports 75xx; test Console 5196;
  - never 5000, 5173-5180, 5190-5195, 8443, 8800, 8844 or 66xx; 8843 only for the full AgentRunner suite, one run at a time.
- **Memory is tight (16 GB):** one heavy build or test at a time; `MSBUILDDISABLENODEREUSE=1`, `-nodeReuse:false`, and `dotnet build-server shutdown` after each.
- **Docs:** `docs/platform-status.md`, `docs/implementation-log.md` (marked NOT YET MERGED), and the help pages (Part 2).
- Expected size: Part 1 about 1.5 to 2 builder-days; Part 2 about 1 builder-day.
