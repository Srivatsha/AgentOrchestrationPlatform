---
name: build-agent-invoke
description: Tier 10 — runs a pinned agent version in a workflow: the agent.invoke node, real tool calling, an allow-list, limits, and a model alias.
---

# Build: Agent Invoke

## Tier & dependencies
- Tier: 10
- Depends on: `build-agent-catalog`, `build-agent-harness`, `build-llm-gateway`, `build-agent-toolkit`, `build-credential-broker`, `build-agent-runner-executor`, `build-agent-catalog-hardening`
- Blocks: `build-library-console`

## Source of truth
- `planning/component-technical-specification.md` §21 and §§7–11

## Current state (checked by the coordinator on master `631e1e4`, 2026-11-11)
- **Agent catalog (merged `7ffd8b7`, hardened `894d497` and `6b1a3ac`):** `src/AgentCatalog/AgentPlatform.AgentCatalog.*`, schema `agents` (migrations 0033 and 0034). Agent and tool versions carry `[RowVersion]`; a draft may pin only Published tools; `ToolVersions` captures the tool name and description at publish. Gateway API for agents and tools exists; maker-checker on publish.
- **Executors:** `AgentRunner.Infrastructure/NodeExecutors/` (`HarnessActionNodeExecutor` is `harness.turn`, `ToolkitActionNodeExecutor`, decision, approval, terminal, webhook), registered in `AgentRunnerInfrastructureServiceCollectionExtensions` (lines ~167-177) and resolved by `DefaultNodeExecutorRegistry` by node type, so a new executor is one more registration.
- **Harness:** `AgentHarness.Application/Dtos/HarnessRequest.cs` is `(RunId, NodeId, TenantId, SystemInstructions, TaskInput, IReadOnlyList<string> ToolSchemas, TokenBudget Budget)`; there is no model field yet. `harness.turn` passes no tools.
- **Promotion gate:** `WorkflowRegistry.Application/Validation/PromotionGraphValidator.cs` and `WorkflowRegistry.Infrastructure/Persistence/PromotionReadiness.cs`, with `registry.AllowedCredentialScopes`.
- **Per-step LLM usage (merged `cddd533`):** `observability.CostLedger.NodeKey` (migration 0035) is written from `LlmRequest.NodeId`, derived by `NodeKey.FromNodeId` in `LlmGateway.Domain`. Keep passing the graph node id through so the run step drawer shows the agent step's model, tokens and cost.
- **Step details:** the run visualizer drawer serves each step's input and output, redacted, from DTF history. Tool calls and results recorded by this chunk show up there, so they must be safe to show after redaction (no credentials in tool arguments or results recorded to history).
- **Parallel chunk:** `build-asset-secrets` (worktree `C:\wt\secret`) may touch `BindingResolver`, `ResolveAssetsActivity` and the Runner DI file. Coordinate by keeping your Runner edits to new files plus the one registration line, and merge master before finishing.

## Deliverables
- [ ] `AgentInvokeNodeExecutor`, registered without a node-type switch
- [ ] Tool schemas passed to the Harness, replacing the empty list for agents
- [ ] Every requested tool call checked against the pinned allow-list
- [ ] Optional model alias through `HarnessRequest` and `LlmRequest`
- [ ] Iteration and token limits with a clear failure category
- [ ] Extend the existing server-side promotion gate: pinned versions are `Published`, and tool credential scopes are declared and on `registry.AllowedCredentialScopes`
- [ ] `agent.invoke` node type in Studio, with a mocked simulator outcome

## Definition of done
- [ ] Golden path: create, publish, pin, promote, and run, with a real tool call through the fake LLM provider and the real Toolkit path
- [ ] A replay test proves a resumed run uses its pinned version after a newer one is published
- [ ] A tool outside the allow-list is refused, recorded, and never reaches a connector
- [ ] Existing `harness.turn` replay tests pass unchanged
- [ ] Full backend test suite passes

## Do not
- Do not resolve "latest" at run time
- Do not let model output choose a connector or credential scope
- Do not pass tool results as system instructions
