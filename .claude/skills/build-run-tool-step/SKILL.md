---
name: build-run-tool-step
description: Tier 10 (lean) — a "Run tool" Studio step that runs a published tool version directly, with no model, so mechanical work (fetch orders, call an API) doesn't need an agent; same governance, cap and artifacts as agent tool calls.
---

# Build: Run Tool Step

## Tier & order
- Tier 10. **Order:** next after the connector framework merge (`36206dfd`); can run alongside `build-console-pagination` (different files); before `build-repo-restructure`.
- Security depth: **threat note** (a step runs a tool without a model; governance must be identical to agent tool calls).
- **Lean mode:** the Frontend Architect or Backend Architect reviews the work itself, one Backend Dev and one UI Dev session, at most one revision cycle.

## Source of truth: owner decision, 2026-11-18 (option A)
Studio's Toolkit Action only lists built-in connectors, so a connection from a definition can only be used through an Agent step and a model. The owner chose **a new step type** that runs a **published tool** directly, keeping tools as the governed unit: connection approved once, tool published by a second person with fixed parameters, then used by an Agent step (the model chooses) or a Run tool step (a fixed call, no model).

## Deliverables
1. **Node type `tool.run`:**
   - **Properties:** a pinned **tool version** (Published only, never "latest"), input bindings per the tool's input schema (`{{...}}` binding rules), optional max records (at most the tool's or connection's cap).
   - **Descriptor:** added to `NodeTypeDescriptorCatalog` (category **action**), with Studio parity exact.
2. **Executor:**
   - runs the tool through the **same path** an agent tool call uses: availability (`ConnectorOperationRule`, internal operations refused), connection scope check (`CONNECTION_CHANGED`), fixed parameters applied and not overridable, outbound rules, 1,000-record cap with `truncated`, results above the sample threshold to the artifact store;
   - output = the result envelope (summary, sample, `artifactRef`, `truncated`);
   - inside an activity (replay-safe); retries per the node's retry settings;
   - an exhausted or refused call is Validation (not retried).
3. **Promotion and save checks:**
   - the pinned tool version must be Published, not archived, and reachable in the workflow's project scope (tenant level or the same project);
   - its connection must be active;
   - otherwise the existing codes: `TOOL_VERSION_NOT_PUBLISHED`, `TOOL_ARCHIVED`, `OPERATION_NOT_AVAILABLE`, `CONNECTION_CHANGED`.
4. **Studio:**
   - a "Run tool" palette entry;
   - an editor with a Published-only tool picker (the same pattern as the agent picker, with a newer-version notice and no auto-switch);
   - input fields generated from the tool's schema, with binding pickers;
   - step details show the summary and "Download full result".
5. Help page: "Run a tool as a step" (when to use Run tool and when to use an Agent step).

## Definition of done
- Tests:
  - save, promotion and run refusals for each code;
  - fixed parameters can't be overridden by bindings;
  - cap, truncation and artifact handoff;
  - replay determinism;
  - parity;
  - the Studio editor.
- The full AgentRunner suite passes (merge rule), plus the touched suites, the Console vitest and `npm run build`.

## Do not
- Do not let this step bypass tool governance: no unpublished tools, no direct connection calls.
- Do not add a third-party library.

## Isolation
- Branch `feat/run-tool-step`, worktree `C:\wt\runtool`, database `AgentPlatformRunTool`, ports 69xx; any test Credential Broker on a free port, never 8843 while another run uses it. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`.
