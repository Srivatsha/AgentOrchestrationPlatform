---
name: build-agent-execution-performance
description: Tier 10 (owner, 2026-11-25). Cut agent run time and cost before the AP milestone. Prompt caching in the LLM Gateway (Anthropic cache_control, cached tokens recorded and priced), tool-result windowing in the Agent Harness (older tool results replaced by a one-line summary), and fewer wasted browser turns (only supported target kinds offered, one-call pagination, steering away from get_text on body).
---

# Build: Agent execution performance

## Order and depth
- Owner, 2026-11-25: before the AP milestone (20 invoices end to end). Starts after run readability phase A merged (master da2ea66c). One chunk at a time; the owner tests on side ports before merge; no agent screenshots.
- Backend Architect (performance); builder Backend Dev (perf) on Sonnet; QA Engineer (perf) on Sonnet at acceptance for the windowing determinism and benchmark tests. No Security Engineer: what reaches providers only shrinks (older tool results summarised) plus Anthropic caching markers; logs and spans unchanged (no prompt text, TelemetryAttributeNames only).
- Backend only. No Console change (settings edited through the existing API; a Console field is a follow-up). One migration (cached-token columns and the window settings), next free number at finish (0064 at start).

## Why (owner-tested evidence)
A Web Navigator run: 12 iterations, 15 tool calls, 2 min 42 s, $0.53, 161,653 input tokens and 2,692 output. Every iteration resends the whole conversation, including full page text (`get_text` on `body`, up to 32,768 characters each) and extracted tables. 3 calls were wasted on `fuzzySelector` targets the engine refuses (TARGET_KIND_NOT_SUPPORTED). Pagination took 4 calls (extract, click Next, extract) although `extract_table` already accepts `pagination`. 20 portal runs today: about 1 hour and $10.

## Deliverables
1. **Prompt caching (LLM Gateway, `AnthropicMessagesLlmProviderClient`; the OpenAI adapter only reads cached counts).**
   - Anthropic request: `system` sent as an array of one text block carrying `"cache_control": {"type": "ephemeral"}`; the last entry of `tools[]` carries the same marker; the last content block of the last message carries it (string content becomes `[{type:"text", text, cache_control}]`; a tool_result block may carry it). At most 4 breakpoints (the API limit). No beta header. Prompts under the minimum cacheable length of the model are simply not cached by the provider (no error).
   - Response usage: read `usage.cache_creation_input_tokens` and `usage.cache_read_input_tokens` (both optional, default 0). `usage.input_tokens` EXCLUDES them. Record PromptTokens as the TOTAL input (input + cache write + cache read) so budgets and dashboards stay comparable, plus the two new counts.
   - Cost: uncached input x input rate + cache write x 1.25 x input rate + cache read x 0.10 x input rate + output x output rate (Anthropic 5-minute cache pricing).
   - OpenAI: caching is automatic; read `usage.prompt_tokens_details.cached_tokens` (optional) into the cache-read count; `prompt_tokens` already includes it. Price cached tokens at the full input rate unless the rate card of the adapter has a cached rate (never under-state cost).
   - Carry the counts end to end: provider `LlmResponse` to the Gateway usage models and cost ledger write (`observability.CostLedger` new columns `CacheReadTokens INT NOT NULL DEFAULT 0`, `CacheWriteTokens INT NOT NULL DEFAULT 0`), to the Runner `LlmGatewayClientAdapter` and Harness `TokenUsage` (optional fields, default 0), to the run steps API model-usage records (`cacheReadTokens`, `cacheWriteTokens`; additive JSON fields). Telemetry, if any: counts only, only through `TelemetryAttributeNames`.
   - The fake provider (`FakeLlmProviderClient`) can report cache counts so tests can drive the path.
2. **Tool-result windowing (Agent Harness, agent mode only).**
   - A pure function in Harness Application (for example `ToolResultWindow.Apply(turns, settings)`) applied to the context before `IPromptAssembler.Assemble` on every iteration. It never changes the returned `AgentContext` or the `HarnessToolCallRecord`s (the Run page keeps full results).
   - Keep the newest N tool results (counted per tool outcome, newest first, across turns) in full. Every older outcome whose result text is longer than a floor (default 600 characters) is replaced IN PLACE (same tool call id, same pairing with its tool_use, provider shape unchanged) by one system-generated line: `[result omitted to save context] tool=<name> outcome=<succeeded|failed|refused> size=<N chars>[ rows=<rowCount or rows.length when the JSON has it>]. Call the tool again if you need it.` Never put result values in the line.
   - Never drop or alter: the pinned task (first User turn), system instructions, any Assistant turn (text or tool calls), User repair turns, submit-tool rejection results, refusal results.
   - Deterministic: same turns + settings give byte-identical output; a result once summarised stays summarised with the same text on every later iteration (stable prefix, so the provider cache still hits up to that point). No clock, no randomness, no I/O.
   - Settings: `agents.TenantAgentSettings.ToolResultWindow INT NULL` (tenant default; NULL = platform default 3) and `agents.AgentVersions.ToolResultWindow INT NULL` (per version; NULL = tenant default). 0 turns windowing off (keep all); allowed 0 to 50 (CHECK). The AgentVersions column is immutable on a Published version like the other version settings (extend `TR_AgentVersions_PublishedImmutable`). Exposed through the existing agent version and tenant agent settings API contracts (additive, optional). Resolved where agent.invoke builds `HarnessAgentOptions` (new optional `ToolResultWindow`, default 3).
   - `harness.turn` (no Agent) unchanged.
3. **Fewer wasted browser turns.**
   - A pure function `BrowserToolRules.NarrowTargetKinds(string schemaJson)`: in `$defs.target`, keep only the `strictSelector` branch of the `oneOf` and set the description to name strictSelector only, with the real selector forms of the engine (see `BrowserTarget.cs`). Narrowing only; a schema without that shape is returned unchanged.
   - Applied in `DeriveSchema` (newly saved or regenerated browser tools store the narrowed schema) AND where the Runner builds the tool schemas it sends to the model for a browser-engine tool (existing published tools get the narrowed schema at send time; their stored version, catalog version and the argument binder are unchanged; the binder still refuses the other kinds).
   - Model-facing descriptions (generated ones in `TemplateConnectionToolService.Describe` for new tools, and appended at send time for existing browser tools of these operations): `get_text` "Read the text of ONE specific element. Do not target body or html; use extract_table for tables."; `extract_table` "Read a table as rows. To read several pages in ONE call, pass pagination {nextButton: {strictSelector}, maxPages}." Confirm `BrowserArgumentBinder.BindExtractTable` and the Playwright `ExtractTableAsync` really follow pages; add a test if none covers multi-page.
   - Document in platform-status what existing tools get (send-time narrowing and hints) and what needs a re-save (stored schema).

## Benchmark (part of the definition of done)
- A Harness test that replays a recorded Web Navigator-style transcript through the real `AgentHarnessService` with a scripted fake LLM client: 12 iterations, 15 tool calls including 3 `get_text` on body (about 30,000 characters each), 2 `extract_table` results (about 8,000 characters each) and small click/navigate results. It records characters and estimated tokens sent per iteration and in total, with window 0 (before) and the default 3 (after). Assert after <= 50% of before; print the numbers.
- An Anthropic adapter test with a stub `HttpMessageHandler`: cache_control placements in the request body; a usage block with cache counts parsed; PromptTokens total and cost checked.
- Wall time cannot be measured with a fake provider; the owner verifies on the demo lab.

## Definition of done
- [ ] Deliverables 1 to 3 as written; migration applied to AgentPlatformOwnerTest only.
- [ ] Benchmark test passes with after <= 50% of before; numbers in the report.
- [ ] Windowing determinism tests: identical output on repeated application; summarised text stable across iterations; tool_use/tool_result pairing intact; task, assistant turns, repair turns, refusals untouched; window 0 = unchanged; HarnessToolCallRecords keep full results.
- [ ] Real implementations exercised: Anthropic adapter request/usage parsing through a stub handler; the real cost ledger write persists the new columns (integration test on OwnerTest); the real settings stores read and write the window columns; the Runner send-time narrowing on a real browser tool schema.
- [ ] Touched LlmGateway, AgentHarness, AgentCatalog, BrowserEngine and Gateway tests green; the full AgentRunner suite runs at merge (coordinator).
- [ ] File headers and doc comments (Steps: walkthroughs) on every touched file; NLog only; no prompt or result text in logs or span attributes.
- [ ] `docs/platform-status.md` (LLM Gateway, Agent Harness, Browser Engine sections; last migration) and `docs/implementation-log.md` (not-yet-merged entry).

## Do not
- No model routing change, no deterministic playbooks, no Runner recording-limit change (run readability phase B).
- Do not change the stored schema, catalog version or binder behaviour of existing published tools; no change to `connectors.ConnectorOperations` rows.
- Do not drop or reorder conversation turns; do not summarise with an LLM call; no clock or randomness in windowing.
- No prompt, tool result, key id or run id in logs, span attributes or metric labels.
- No Console change; no new permission; no new third-party library (no Anthropic SDK; keep the HTTP adapter).
