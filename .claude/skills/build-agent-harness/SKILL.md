---
name: build-agent-harness
description: Tier 2 — the per-node reasoning loop, assemble → call → parse → invoke, plus context-window management.
---

# Build: Agent Harness

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks) — code against `build-llm-gateway`'s and `build-agent-toolkit`'s interfaces, which are already fixed in the spec; do not wait for their full implementations to start
- Depends on: interfaces from `build-llm-gateway` (`ILlmClient`) and `build-agent-toolkit` (`IToolInvoker`)
- Blocks: `build-agent-runner-executor` (every action/reasoning node calls into this)

## Source of truth
- `planning/component-technical-specification.md` §8 — `IAgentHarness`, `IContextCompactor`, `IPromptAssembler`, `IToolCallParser`, full contracts
- Chat decisions on record: prompt-cache-friendly ordering (stable content first, volatile last), a hard max-tool-call-iteration ceiling independent of model behavior

## Scope
The loop that runs inside one graph node when that node needs an agent's reasoning, not the graph interpretation itself (that's `build-agent-runner-executor`).

## Deliverables
- [ ] `IAgentHarness.RunTurnAsync` — the full assemble/call/parse/invoke/loop cycle described in the spec's Steps
- [ ] `IPromptAssembler` — stable content (system instructions, tool schemas, knowledge) ordered before volatile content (recent tool output), for Gateway-side prompt-cache hits
- [ ] `IContextCompactor` — sliding-window or summarization-based reduction that never drops turns flagged as "pinned" (e.g., original task instructions)
- [ ] `IToolCallParser` decoupled from any one provider's function-calling schema shape

## Definition of done
- [ ] Token budget is checked before every LLM call, not reacted to after a failure response
- [ ] Max-tool-call-iteration ceiling is enforced and tested with a fake `ILlmClient` returning a runaway scripted tool-call sequence
- [ ] Compaction tested against a fixed transcript fixture for information loss — pinned instructions must survive every compaction pass
- [ ] The harness's internal tool-call loop (an agent reasoning about what to do next) is clearly distinguished in code and tests from the workflow graph's loop-back edges (a different mechanism, per the walking-skeleton's sample workflow) — do not conflate the two

## Do not
- Do not give this component a direct provider SDK reference — it calls `ILlmClient`, which the Gateway implements
- Do not let this component invoke a connector directly — it calls `IToolInvoker`, which the Toolkit implements
