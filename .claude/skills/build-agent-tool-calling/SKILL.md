---
name: build-agent-tool-calling
description: Tier 10 — agents call tools with real models (Anthropic and OpenAI), with separate message roles and tool-call limits set per agent version under a tenant maximum.
---

# Build: Agent Tool Calling with Real Models

## Tier & dependencies
- Tier: 10
- Depends on: `build-agent-invoke` (merged `d455d78`), `build-llm-provider-settings` (per-project keys and model catalog)
- Agent invoke at run time: Architect on Opus; `security-agent` and `qa-test-engineer-agent` mandatory, with re-review of every blocking fix.

## Source of truth: owner decisions, 2026-11-12
- Tool calling must work with real models, not only the fake provider.
- **Message roles:** amend spec §8 and §21 so system instructions, the user task and tool results travel in separate roles (system, user, assistant tool calls, `tool_result`), never as one user message, and tool results never become system instructions.
- **Caps:** tool-call limits become a setting on each agent version (per response and per node), bounded by a tenant-wide maximum, replacing the fixed 8 and 32.
- **Cross-project pins:** a workflow may pin an agent from another project in the same tenant (allowed, as today). Record it in spec §21.
- **Tools without a credential scope** stay refused at dispatch (unchanged).

## Current state (on master `0881c2c`)
- `agent.invoke` (`AgentInvokeNodeExecutor`, `PinnedToolBinding`) works end to end only with `FakeLlmProviderClient`. `AnthropicMessagesLlmProviderClient` and the OpenAI client don't send tool schemas or parse tool calls.
- The prompt is sent as one user message. Caps are code constants (8 per response, 32 per node).
- Agent versions live in the `agents` schema (migrations 0033 and 0034); a new cap field needs an additive migration and a publish-time snapshot so a pinned version's caps never change.
- Open follow-ups from agent invoke: archived tools aren't refused; `agents.view` is missing from the Console permission matrix; there's no SQL-level test for an unresolvable pinned tool. Include all three.

## Update after build-llm-provider-settings (merged `6c77e95`, 2026-11-12)
- Provider keys are now per project (tenant default optional), resolved per call and attached per `HttpRequestMessage` through `Options`; the old platform key is retired. Real-provider tool calling must use that path; never cache a key in an adapter.
- Routing is in `llm.Routes`/`llm.RouteChainEntries` (spec §9); the dev tenant's `standard` and `high-accuracy` aliases point at Anthropic. Tests must not need a real key: use the stub HTTP provider.
- Usage rows carry project, user and key ref; tool-calling turns must keep that attribution.

## Deliverables
- [ ] Anthropic Messages and OpenAI Chat adapters send tool schemas, parse tool calls, and send tool results back in the provider's native format, behind the existing provider abstraction. Provider-specific shapes stay inside the adapters.
- [ ] Separate message roles end to end (Harness request model, LLM Gateway request model, adapters), and spec §8 and §21 amended.
- [ ] Per-version caps (per response, per node) with a tenant maximum setting; validated on draft save and on publish; the executor enforces min(version, tenant maximum).
- [ ] Archived tool versions refused at pin and at run; `agents.view` added to the Console permission matrix; a SQL-level test for an unresolvable pinned tool.
- [ ] Studio and Agent Hub: the agent version editor (where it exists) shows the caps; the Studio inspector shows them read-only for a pinned version.
- [ ] Help pages updated.

## Definition of done
- Adapter tests against recorded provider responses (no live calls in CI): tool schema out, tool call in, tool result out, multi-turn, malformed tool call refused, unknown tool refused.
- A golden-path run with a stub HTTP provider that speaks each provider's wire format, with no outside network.
- A replay test: a resumed run keeps its pinned version's caps after a newer version is published.
- Existing `harness.turn` and `agent.invoke` tests pass unchanged except where roles intentionally changed.
- Full backend and Console suites pass. Security and QA sign-off, with re-reviews.

## Do not
- Do not let a model choose a connector, operation or credential scope.
- Do not put tool results in the system role.
- Do not make live provider calls in tests.

## Isolation
- Branch `feat/agent-tool-calling` from `master`, worktree `C:\wt\tools`, database `AgentPlatformTools`, ports 85xx. Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
- Status docs not edited on the branch; ready-to-paste blocks in the report.
