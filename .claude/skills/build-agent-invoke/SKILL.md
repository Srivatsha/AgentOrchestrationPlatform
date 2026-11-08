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
