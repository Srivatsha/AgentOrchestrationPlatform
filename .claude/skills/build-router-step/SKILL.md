---
name: build-router-step
description: Queue step 17.1a (owner go-ahead 2026-12-02; ADR 0007 section 6; mockup approved) - a Router workflow step (agent.router) where an agent picks exactly one drawn, named line and records a reason, refuses invented lines, takes a required fallback line on any failure, decided in a recorded activity (replay-safe, versioned orchestration change), with the Studio panel and the run page showing the line taken and why. Agents as tools and sub-steps are 17.1b.
---
<!-- File: SKILL.md. Build brief for step 17.1a. Design: docs/architecture/decisions/0007-guarded-agentic-orchestration.md section 6 (owner answers 11.1). Mockup: https://claude.ai/artifact/GRp3edKid9LxUSW9LmMZUK (tab 1, and the run page "Took ... and why" box on tab 3). -->

# Build: Router step (17.1a)

## Read first
- ADR 0007, sections 6 (Router step), 10 and 11.1.
- ADR 0002 (typed agent contracts, the structured-output `submit_result` tool with one repair attempt, and starter template row 4, Classifier / Router).
- The mockup above: tab 1 (Studio canvas and Router panel) and tab 3 (the run page "Took: <line>" box with the reason). The sub-steps tree on tab 3 is **17.1b, not this chunk**.
- How existing steps work:
  - `NodeTypeDescriptorCatalog` and the node type reference that Studio must match exactly;
  - the Decision step (labelled branches and the canvas connectors, build-canvas-connectors);
  - the agent step activity and the Harness;
  - the orchestration versioning pattern and the replay tests in the AgentRunner suite;
  - the run timeline and step details (build-run-step-details, build-run-readability).
- CLAUDE.md and `.claude/agent-working-rules.md`.

## What the owner approved (2026-12-02)
1. **A new node type, `agent.router`, labelled "Router"** in the Studio palette next to Decision.
   - **The author:**
     - picks the agent that decides: a published agent version whose contract fits the Classifier / Router shape, so existing router template agents work;
     - binds what it reads from earlier steps;
     - draws two or more outgoing lines, naming each one with a short description.
2. **At run time,** the agent chooses **exactly one** line and returns a short **reason**.
   - The output schema is an enum of the drawn line names plus `reason`. The enum is built from the version's drawn lines, never from a list in code.
   - Anything else fails validation, with the one repair attempt of ADR 0002.
3. **A required fallback line.**
   - Validate and publish refuse a Router without a fallback, and the server rule matches Studio exactly.
   - **The fallback is taken when:**
     - the model fails or times out;
     - the answer is still invalid after the repair;
     - the budget is exhausted.
   - The recorded reason is then `fallback`, with a plain cause (for example "model timed out").
4. **Replay-safe.**
   - The decision is made inside an **activity**, and its result (line, reason, fallback flag, usage) is recorded in history.
   - On replay the orchestration reads the recorded result and never calls the model again.
   - This is a **versioned orchestration change**: existing runs replay unchanged.
5. **The run page.** The Router step shows "Took: <line>" with the reason in plain words, and the other lines and whether the fallback was used.
   - If it fell back, it reads "Took: <line> (fallback)" with the cause.
   - Token and cost totals appear on the step, as for agent steps today.
6. **Audit and telemetry.**
   - The router decision is part of the run's existing step and audit records. Add no new audit trail unless agent steps are audited today; if they are, add the router decision the same way.
   - Telemetry uses the existing names and emitters. Never put a prompt, reason text or run id in span attributes or metric labels.
7. **Budget and limits.** The existing per-node and per-run token and cost caps apply. Exhausting them takes the fallback.

## Data, not code
- **Data:**
  - the node type comes from the node type catalog the platform already uses (follow its pattern; if node types are seeded rows, add a row);
  - the line names and descriptions are workflow version data;
  - limits come from existing tenant settings.
- **Code:** the router activity, the schema builder from drawn lines, and the validation rule.
- Don't hard-code line names, kinds or limits.

## Scope
- **Back end:**
  - the node type;
  - Studio validation and publish validation (lines, fallback, agent contract);
  - the router activity;
  - the orchestration branch selection, versioned;
  - the run step details.
- **Console:**
  - the palette item;
  - the Router panel (agent, input binding, lines with descriptions, fallback picker);
  - canvas labels on the lines (fallback dashed);
  - validate messages;
  - the run page "Took ... and why" box;
  - help pages (Workflow Studio, Runs).
- **Docs:** `docs/platform-status.md`, and `docs/implementation-log.md` (marked NOT YET MERGED).
- **Migration:** only if needed (for example a node type seed row or a run step column). Take the next free number when you finish (the last is 0085) and say why.

## Out of scope (17.1b and later)
- Agents calling agents, the Kind column and badge, delegate pins, depth, cycle and budget inheritance.
- The sub-steps tree on the run page.
- Autonomy zones (17.3) and External agents (17.2).

## Tests
- **Schema and validation:**
  - the enum is built from the drawn lines;
  - an invented line is refused, repaired once, then falls back;
  - a missing fallback is refused at validate and at publish, and Studio and the server agree.
- **Activity:**
  - a valid choice takes that line and records the reason;
  - timeout, model error and exhausted budget each take the fallback with the cause recorded.
- **Replay:**
  - replaying a completed Router run never calls the model (count the calls) and takes the recorded line;
  - existing workflow versions replay unchanged (versioning test).
- **End to end,** against real SQL on OwnerTest: a workflow with a Router and three lines runs each line in turn with a fake or real model, plus a fallback run.
- **Console (vitest):** the palette item, the panel, the fallback required in validate, the canvas line labels, and the run page box, including the fallback wording.
- **Test data:** fixed test data only (Test Main, `tst-` names). Never insert tenants or users.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only, with the migration applied by the migration tool and `--connection-string`;
  - header and doc comments with "Steps:"; NLog only;
  - orchestration deterministic and versioned;
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge;
  - no hand-written DML or DDL.
- If a tool call is refused, stop and report it.
- **Isolation:**
  - worktree `C:\wt\router`, branch `feat/router-step` from master (b9ee29a3 or later);
  - ports 73xx; test Console 5194 if needed;
  - never 5000, 5173-5180, 5190-5193, 8443, 8800, 8844 or 66xx; 8843 only for the full AgentRunner suite, one run at a time.
  - The owner's side-port app is running on 8800, 8844 and 5190 against OwnerTest; leave it alone.
- **Memory is tight (16 GB):** one heavy build or test at a time; `MSBUILDDISABLENODEREUSE=1`, `-nodeReuse:false`, and `dotnet build-server shutdown` after each.
- **Suites at merge:**
  - the **full AgentRunner suite** (orchestration change);
  - the Agent Harness, WorkflowRegistry and AgentCatalog suites;
  - the Console suite and `npm run build`.
- **Reviews:** QA (replay, fallback, Studio and server agree) and Security (prompt and reason handling, telemetry hygiene, budget). At most 2 revision cycles.
- Expected size: about 2 builder-days.
