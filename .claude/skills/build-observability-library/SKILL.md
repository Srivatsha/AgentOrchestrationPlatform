---
name: build-observability-library
description: Tier 1 — shared OpenTelemetry instrumentation plus the LLM-specific span emitter every service and the Gateway wire in.
---

# Build: Observability Library

## Tier & dependencies
- Tier: 1 (parallel with `data-model-migrations`, `multitenancy-library`)
- Depends on: Tier 0 sign-off
- Blocks: `build-llm-gateway` directly (it emits LLM spans through this); every other Tier 2 service indirectly (correlated tracing)

## Source of truth
- `planning/component-technical-specification.md` §13 — `ITraceEnricher`, `ILlmSpanEmitter`, `ITelemetryExporter`, full contracts
- Chat decision on record: instrument LLM calls at the Gateway only, using the OpenInference/OTel GenAI convention, exported to Arize or a self-hosted Phoenix instance depending on the data-residency answer (still open — see "Do not" below)

## Scope
A shared library every service references at startup: general OTel trace/log/metric wiring via `ITraceEnricher`, plus the LLM-specific `ILlmSpanEmitter` used exclusively by the LLM Gateway (not by every node executor individually).

## Deliverables
- [ ] `ITraceEnricher.EnrichCurrentTrace` — attaches `RunId`/`TenantId`/`WorkflowVersionId` as OTel baggage at a run's true entry point
- [ ] `ILlmSpanEmitter.EmitLlmCallSpan` — OpenInference-shaped span with token counts, latency, cost, and redacted content only
- [ ] At least one `ITelemetryExporter` implementation wired up (App Insights or Grafana/Tempo for general traces) plus a second, swappable one for LLM spans (Arize or Phoenix — pick per the open decision, don't block on it, make the exporter swappable via config)
- [ ] Fire-and-forget export semantics: an exporter failure must never propagate as an exception to the caller

## Definition of done
- [ ] Correlation test: a fake end-to-end call produces the same `RunId` in a log line, a general trace span, and an LLM span
- [ ] Exporter-failure test: a fake exporter that always throws does not fail the calling node's execution
- [ ] Sampling policy defined and documented: always keep error traces regardless of sample rate
- [ ] LLM span content passes through the same redaction filter the Gateway applies outbound — verify this is actually shared code, not a second implementation that can drift

## Do not
- Do not hardcode Arize as the only exporter — the tenant data-residency question from the blueprint's "Two open questions" section is still unresolved; this library's job is to make the exporter swappable, not to resolve that question itself
- Do not instrument LLM calls anywhere except inside the Gateway — that placement decision is deliberate (see `build-llm-gateway`) and this library shouldn't make it easy to bypass by exposing `ILlmSpanEmitter` to arbitrary callers
