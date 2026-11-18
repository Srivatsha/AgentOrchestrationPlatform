---
name: build-prompt-library
description: Tier 10 — reusable, versioned prompts in Agent Hub, pinned by version from agents and LLM steps, with second-person publish, usage per prompt version, and a playground on the project's own key.
---

# Build: Prompt Library

## Tier & dependencies
- Security depth: **threat note** (maker-checker publish, template injection, playground spend).
- Tier: 10
- Depends on: `build-agent-catalog`, `build-agent-invoke`, `build-agent-tool-calling` (separate system and task roles, which is where prompts plug in), `build-library-console` (Agent Hub screens), `build-llm-provider-settings` (project keys, usage attribution)
- Prompts go into agent runs: Architect on Opus; `security-agent` and `qa-test-engineer-agent` mandatory, with re-review of every blocking fix.

## Source of truth: owner decisions, 2026-11-12
- A prompt library in Agent Hub (a **Prompts** tab).
- Prompts are usable by **both agents and LLM steps** (`harness.turn`).
- Publishing needs **a second person**, the same maker-checker rule as tools (`tools.publish`, migration 0034).
- The **playground uses the project's own provider key**, and its usage is recorded like any other call.
- Same rule as agents (§21): pinned by version, never "latest".

## Current state (on master `e680c00`)
- Prompts are written inline: `agents.AgentVersions.SystemInstructions` (data model §21) and the `SystemInstructions` property of a `harness.turn` node (`AgentRunner.Infrastructure/Options/HarnessActionNodeOptions.cs`, `NodeExecutors/HarnessActionNodeExecutor.cs`). No reuse, versions or review.
- The Agent Catalog component (`src/AgentCatalog/AgentPlatform.AgentCatalog.*`, schema `agents`, migrations 0033 and 0034) already implements versioned, maker-checker objects for agents and tools, with publish-time snapshots, `[RowVersion]`, and permissions `agents.*` and `tools.*`. Follow that pattern; don't invent a second one.
- Bindings: `AgentRunner.Application/Bindings/BindingResolver.cs` resolves `{{...}}` bindings and refuses Credential assets; secret Text assets are masked at read time by value (`c448d26`).
- Usage: `observability.CostLedger` carries `NodeKey`, `ProjectId`, `UserId` and `ProviderKeyRef` (0035, 0037). Step details show each step's redacted input (`cddd533`).

## Deliverables
- [ ] **Prompts and prompt versions** in the Agent Catalog component (next free migration): name, purpose, role (System or Task), template text, declared variables (name, type, required, description), example inputs, optional model hint (a logical alias, never a real model id), status Draft, Published or Archived. Published versions are immutable (trigger, as for agents and tools).
- [ ] **Maker-checker publish:** permissions `prompts.manage` (Admin, Project Owner, Author) and `prompts.publish` (Admin, Project Owner, Approver), seeded by migration; the publisher must differ from the version's author; publish exactly the reviewed version (row version check).
- [ ] **Pinning:** an agent version may pin a System prompt version and optionally a Task prompt version in place of inline instructions (inline stays supported); a `harness.turn` node may pin prompt versions by id. Only Published versions can be pinned; drafts and "latest" are refused at save, at promote (extend the promotion gate) and at run.
- [ ] **Rendering:** variables are filled from the agent's or step's inputs and bindings with the existing binding rules; a missing required variable fails the step with category Validation; secret assets can't be inserted. Rendering happens in an activity so replay stays deterministic, and the rendered text plus the prompt version id is recorded for step details (redacted on read, as today).
- [ ] **Usage per prompt version:** record the prompt version id on LLM calls (a nullable column on `observability.CostLedger` and on the LLM call telemetry), and show cost, tokens and latency per prompt version.
- [ ] **Agent Hub Prompts tab:** list with search; editor with variables and examples; version history and diff; publish (second person); "Used by" (agents and workflows pinning each version); usage per version; **Playground**: choose a model alias, fill sample values, run once on the project's key (usage recorded with the user and project), view the rendered prompt and the response.
- [ ] **Studio and agent editor:** pick a prompt version for a `harness.turn` step and for an agent version; show the pinned version read-only on pinned items.
- [ ] Help pages for prompts, the playground, and pinning.

## Definition of done
- Real-database tests for:
  - immutability of published versions;
  - publish by a second person only, and of the reviewed version only;
  - pin rules (draft, archived, other tenant and "latest" refused);
  - promotion-gate checks;
  - usage rows carrying the prompt version id;
  - tenant and project isolation.
- A replay test: a resumed run keeps its pinned prompt version after a newer version is published.
- Rendering tests: typed variables, a missing required variable, secret-asset refusal, and escaping, so a variable value can't inject template syntax.
- The playground spends the project key and records usage; it is refused without `prompts.manage` or project membership.
- Full backend and Console suites pass. Security and QA sign-off, with re-reviews.

## Do not
- Do not resolve "latest" at run time.
- Do not put tool results or variable values into the system role unless the prompt's own role is System and the value is a declared variable.
- Do not let a prompt carry a real model id or provider key.
- Do not build evaluation test sets or automatic A/B splits yet (later chunk).

## Isolation
- Branch `feat/prompt-library` from `master`, worktree `C:\wt\prompts`, database `AgentPlatformPrompts`, ports 89xx. Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
- Status docs not edited on the branch; ready-to-paste blocks in the report. Help pages edited on the branch.
