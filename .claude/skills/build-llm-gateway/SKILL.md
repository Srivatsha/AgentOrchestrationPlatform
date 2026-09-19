---
name: build-llm-gateway
description: Tier 2 — the single choke point every LLM call passes through: provider routing, rate limiting, redaction, cost accounting, telemetry.
---

# Build: LLM Gateway / Model Router

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks)
- Depends on: `build-observability-library` (emits spans through it), `build-multitenancy-library` (per-tenant routing/budget)
- Blocks: `build-agent-harness` (its only path to a model), `build-agent-runner-executor` (transitively)

## Source of truth
- `planning/component-technical-specification.md` §9 — `ILlmProviderClient`, `IModelRoutingPolicy`, `ILlmGateway`, full contracts
- `planning/data-model-specification.md` §4.8, §8.8 — the `observability.CostLedger` table this writes to
- Chat decisions on record: instrument here (not per-node) using OpenInference/OTel GenAI conventions; provider fallback chain is per-tenant configurable

## Scope
Every LLM call in the platform routes through this. No other component holds a direct provider SDK reference.

## Deliverables
- [ ] At least one real `ILlmProviderClient` adapter (whichever provider is the org's primary) plus the interface shape proven to support a second provider without changing calling code
- [ ] `IModelRoutingPolicy.ResolveAsync` — per-tenant routing table, cheap-model-for-simple-nodes / frontier-model-for-reasoning-nodes policy, circuit-breaker-aware fallback
- [ ] `IRateLimiter` — per-provider token-bucket limits with queued backoff, not immediate failure, up to a configured max wait
- [ ] `IRedactionFilter` run on the outbound prompt before the network call, and again on what gets recorded in the emitted span
- [ ] Per-run and per-tenant token budget enforcement against `tenancy.TenantQuotas`, writing to `observability.CostLedger` after every call

## Definition of done
- [ ] Fallback chain tested by simulating a primary-provider outage and asserting the secondary is used
- [ ] Redaction filter tested against a fixture list of known-sensitive field patterns, and proven to run before the outbound call (not just before logging)
- [ ] Provider API keys are fetched via the Credential Broker or Vault directly — never in appsettings or an environment variable committed anywhere
- [ ] A run's token budget being exceeded produces a result the caller can halt gracefully on, not a raw exception

## Do not
- Do not let `build-agent-harness` or any node executor reference a provider SDK type directly — if that happens, this Gateway has been bypassed and the redaction/budget/telemetry guarantees are void for that path
- Do not couple the redaction policy's implementation to any one exporter — `build-observability-library` needs the same filter, not a second copy of it
