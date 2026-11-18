---
name: build-opentelemetry
description: Tier 10 — OpenTelemetry traces and metrics from every service over OTLP, one trace per run across services, and LLM spans following the GenAI conventions with project and user attribution.
---

# Build: OpenTelemetry

## Tier & dependencies
- Tier: 10
- Depends on: `build-observability-library`, `build-llm-provider-settings` (project, user and key attribution on LLM calls)
- Runs after `build-llm-provider-settings`, because both touch the LLM Gateway telemetry path.
- Runs after `build-platform-api-consolidation` (owner, 2026-11-12), so it instruments the final three hosts: Platform API, Agent Runner Worker and Credential Broker.

## Source of truth
- Spec §9 step 6: the LLM Gateway emits an **OpenInference-shaped span** via `ILlmSpanEmitter` for every call, tagged with RunId, NodeId and TenantId. Build on that emitter and the Observability library; don't add a second LLM telemetry path.

## Owner decision, 2026-11-12
"It should have OpenTelemetry as well", alongside per-project and per-user LLM usage.

## Current state (on master `d8c06e9`, after the Platform API consolidation)
- **Three hosts:** `src/PlatformApi/AgentPlatform.PlatformApi` (Gateway, Registry and Approvals routes, trigger scheduler and SLA escalations as lease-guarded background services, service routes under `/internal/v1`), `AgentPlatform.AgentRunner.Worker`, `AgentPlatform.CredentialBroker.Api`. The old Gateway, Registry and Approvals hosts are gone. Gateway-to-Registry and Gateway-to-Approvals hops are in-process calls now; the only cross-process hops are Runner → Platform API (`/internal/v1`, RS256 service token), Runner → Credential Broker, and Runner/Platform API → LLM providers. Propagate trace context over exactly those.
- Callers are user or service principals; never put a token, key id, service-account secret or principal claim set in a span attribute (`client_id` of a service account is fine).
- `src/Observability/AgentPlatform.Observability.*` has its own telemetry model: an `ObservabilityActivitySource`, an `ActivityTraceEnricher`, and two keyed `ITelemetryExporter` groups ("general" and "llm") with sampling. Exporters are only `File` and `Null` (`ObservabilityServiceCollectionExtensions.CreateExporter`). No OpenTelemetry SDK or OTLP package is referenced.
- The LLM Gateway publishes LLM call telemetry through `ILlmCallTelemetryPublisher`. Every service's appsettings sets `Observability:GeneralTraceExporter` and `LlmSpanExporter` (dev: `Null`).

## Owner decision, 2026-11-14: vendor-neutral
Switching to Arize or another SDK later must be easy. Component code uses only the platform seams (`ILlmSpanEmitter`, `ILlmCallTelemetryPublisher`, Observability interfaces) and BCL `System.Diagnostics` (`ActivitySource`, `Meter`). All SDK and exporter wiring sits in one adapter (for example `AgentPlatform.Observability.OpenTelemetry`) behind one registration call per host. The exporter is chosen by configuration (Otlp, File or Null; Arize via OTLP with OpenInference attributes). Attribute names are defined once. Tests: an alternative exporter can replace OpenTelemetry without component changes, and an architecture test checks that only the adapter and hosts reference `OpenTelemetry.*`.

## Folded-in follow-ups from build-llm-provider-settings (owner, 2026-11-12)
- Orphaned Vault secrets: replacing a Vault-held key on a host without Vault (or after a prefix change) leaves the old secret behind; the delete path rewrites every `/data/` segment instead of only the first.
- A test that the Vault client never logs headers.
- Rolling key-encryption key rotation (accept old and new key ids while re-encrypting), instead of re-entering every key.
- Composite foreign keys so a project key row's project belongs to its tenant.
- With "require project keys" on, a chain that puts the fake provider first must not answer.
- The Console shows a clear message when a key delete is refused with 409.

## Deliverables
- [ ] OpenTelemetry SDK in all three hosts (Platform API, Agent Runner Worker, Credential Broker), with pinned package versions, configured from `Observability:Otlp` (endpoint, protocol, headers from a secret source, sampling). When no endpoint is set, nothing is exported and nothing fails. Keep `File` and `Null` as options.
- [ ] Tracing: ASP.NET Core, HttpClient and SQL client instrumentation; W3C trace context propagated Gateway → Runner (through the run start and DTF activities, without breaking replay determinism) → LLM Gateway, Toolkit, Credential Broker and Approvals, so one run is one trace. Background services (trigger scheduler, SLA escalations) start their own root activities, and a trigger-started run links to the trigger fire. Activity names for run, node and tool call.
- [ ] LLM spans keep the OpenInference shape (spec §9) and also carry the OpenTelemetry GenAI semantic conventions (`gen_ai.system`, `gen_ai.request.model`, `gen_ai.response.model`, `gen_ai.usage.input_tokens`, `gen_ai.usage.output_tokens`, `gen_ai.operation.name`), plus platform attributes for tenant, project, user, run, node and cost. Prompt and response content are off by default and, when enabled, pass the same redaction as run payloads.
- [ ] Metrics: token usage and cost by tenant, project, model and user; LLM latency; run counts and durations by outcome; approval wait time. Never high-cardinality labels such as run ids on metrics.
- [ ] Logs: NLog keeps writing as today; add trace and span ids to log entries so logs line up with traces.
- [ ] `docs/local-development.md`: how to view traces locally (an OTLP collector such as Jaeger or the .NET Aspire dashboard, when Docker is available), and a docker-compose service for it, off by default.

## Definition of done
- Tests with an in-memory exporter: one trace spans the Gateway and the Runner for a run; LLM spans carry the GenAI attributes and project and user; no secret or prompt content appears by default; replay tests still pass.
- Hosts start with no OTLP endpoint configured.
- Full backend suites pass.

## Do not
- Do not export prompts or responses by default.
- Do not put secrets, API keys or raw payloads in span attributes.
- Do not let telemetry calls make orchestration code non-deterministic.

## Isolation
- Runs in parallel with `build-library-console` (Agent Hub). Don't edit the Agent Hub files (Console `agent-hub`/agents/tools pages, `ToolsController`, `AgentsController`, the harness tool-call cap counting). If you must touch one, stop and report.
- Take the next free migration number when you finish (last on master: `0041`); Agent Hub may also add one.
- Branch `feat/opentelemetry` from `master`, worktree `C:\wt\otel`, database `AgentPlatformOtel`, ports 86xx. Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
- Status docs not edited on the branch; ready-to-paste blocks in the report.
