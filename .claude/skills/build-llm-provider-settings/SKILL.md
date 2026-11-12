---
name: build-llm-provider-settings
description: Tier 10 — model catalog per tenant, an LLM provider API key per project (write-only, never shown back), and LLM usage recorded per project and per user.
---

# Build: LLM Provider Settings (models, per-project keys, usage attribution)

## Tier & dependencies
- Tier: 10
- Depends on: `build-llm-gateway`, `build-agent-invoke` (merged `d455d78`), `build-run-step-details` (per-step usage, `cddd533`), `build-projects-service`, `build-identity-access-service`, `build-asset-secrets` (write-only secret pattern, `c448d26`)
- Blocks: `build-agent-tool-calling` (real-provider tool calls use the key chosen here)
- Security-sensitive (credentials). Architect on Opus; `security-agent` mandatory, and every blocking fix is re-reviewed before approval.

## Source of truth
- **Spec §9 (LLM Gateway / Model Router) is the design; this chunk completes it, it does not add a parallel system.** The LLM Gateway is the one place that holds provider keys and decides the model: `IModelRoutingPolicy` reads the tenant's routing table (by complexity hint or logical alias), with a per-tenant fallback chain and per-provider circuit breakers; callers and agent definitions only name a logical alias (§21), so switching models is a routing change in the Gateway, never an agent or workflow edit. Keys come from the Credential Broker / Vault, never appsettings (§9 Security). Blueprint: "LLM Gateway / model router: one place holding provider keys, multi-provider fallback, rate limiting, and redaction".
- Owner reminder, 2026-11-12: "this was already discussed and documented. LLMGateway should be there and the models can be easily switched."

## Owner decisions, 2026-11-12
- "We need different model names, API key. Each project should have its own key to call the models, to capture the usage per project and per user."
- OpenTelemetry is a separate chunk (`build-opentelemetry`); this chunk records the attribution data it will export.

## Current state (checked by the coordinator on master `0881c2c`)
- **Keys:** `LlmGateway.Application/Interfaces/IProviderKeySecretStore.cs` is `GetApiKeyAsync(providerId)`: one key per provider for the whole platform, from Vault (`VaultHttpProviderKeySecretStore`) or `InMemoryProviderKeySecretStore` in dev. `ProviderApiKeyDelegatingHandler` puts the key on each provider HttpClient (`LlmGatewayServiceCollectionExtensions`, around lines 176-211). Its header explains why provider keys bypass the Credential Broker (the Broker issues run-scoped leases tied to `execution.RunHistory`).
- **Models:** routing comes from appsettings: `LlmRouting:DefaultChainsByComplexityHint` (provider and model chains), `LlmRouting:TenantModelAliases` and `LlmRouting:ModelAliases`; the Gateway's `appsettings.json` lists aliases `standard` and `high-accuracy`. Agent versions carry a logical alias (agent invoke). Providers: `AnthropicMessagesLlmProviderClient`, an OpenAI client, and `FakeLlmProviderClient`.
- **Usage:** `observability.CostLedger` has `RunId` (nullable), `TenantId`, `Provider`, `Model`, tokens, `CostUsd`, `RecordedAt`, and `NodeKey` (0035). No project, no user, no key reference. Studio's AI chat also calls the LLM Gateway, with no run.
- **Write-only secret pattern** to copy: secret Text assets (`c448d26`): the value is projected out in SQL, there is no reveal control, and changing the flag needs a new value.

## Deliverables
- [ ] **The Gateway's routing table, switchable without a redeploy:** move the §9 tenant routing table out of appsettings (`LlmRouting:*`) into the LLM Gateway's own tables (next free migration at finish; 0037 today): per tenant, each logical alias or complexity hint maps to an ordered fallback chain of (provider, real model id), with context window and prices per 1K input and output tokens. Seed today's appsettings values as defaults. The existing `IModelRoutingPolicy` reads it (cached briefly, invalidated on change), so an Admin switches the model behind `standard` in one place and the next call uses it. Agent versions keep pinning an alias; an unknown alias is refused, as today. Keep it inside the LLM Gateway component (Clean Architecture boundaries), not in the Agent Catalog or Gateway API projects.
- [ ] **Provider API keys per project:** a key per (tenant, project, provider), plus an optional tenant default per provider that a project can override. A tenant setting "require project keys" refuses calls from a project with no key of its own (default off). Keys are write-only: set, replace and delete, never read back; the API and Console show only "set", last 4 characters and when it was last changed. At rest: Vault when configured (`IProviderKeySecretStore` grows a scope); for local dev without Vault, an encrypted store with the key-encryption key from configuration. Never plaintext in the database, logs, telemetry, exceptions or history. Record the design in the ledger.
- [ ] **Key resolution per call:** each LLM call resolves the key for the run's or chat's project (project key, then tenant default, then refuse with a clear category). The key is applied per request, not baked into a shared HttpClient, so two projects never share a key by accident. Cache with a short lifetime, and invalidate on change.
- [ ] **Usage attribution:** add nullable `ProjectId`, `UserId` and `ProviderKeyRef` (an opaque key id, never the secret) to `observability.CostLedger` (additive, no backfill). Runs record the project and the user who started the run (a trigger records its trigger identity); Studio chat records the author and the workflow's project. The Gateway exposes `GET /api/v1/usage` grouped by project, user, model and day, tenant-scoped and needing a new permission (`usage.view`: Admin, Project Owner for their own projects).
- [ ] **Permissions:** new `llm.settings.manage` (Admin: tenant models and default keys; Project Owner: their project's keys) seeded into personas by migration, enforced in the services and the Console permission matrix.
- [ ] **Console:** a Configure > Models page (the tenant's routing: alias to model chain, Admin; switching a model is one edit), a Project "AI keys" tab (set, replace or delete per provider; shows only "set", last 4 characters and the date), and a project Usage tab (tokens and cost by model and user for a date range). Help pages for each.
- [ ] **Docs:** `docs/local-development.md` explains how to set a dev key safely (never committed).

## Definition of done
- Real-database tests:
  - a key is never readable through any API;
  - project key over tenant default, and refusal when required and missing;
  - another tenant's or project's key is never used;
  - a CostLedger row carries project, user and key ref for a run and for Studio chat;
  - usage grouping is tenant-scoped;
  - permissions are enforced;
  - the migration applies on a seeded database.
- An LLM Gateway test proves two projects' calls go out with their own keys, with a fake provider capturing the header.
- Full suites pass: LLM Gateway, Gateway, Agent Runner, Projects, Identity Access, Observability and Console, plus `npm run build`.
- Security review, with re-review of every blocking fix.

## Do not
- Do not put provider keys in assets, appsettings, environment files committed to the repo, history, telemetry or logs.
- Do not route provider keys through the run-scoped Credential Broker lease API.
- Do not change orchestration code.
- Do not add OpenTelemetry exporters here (that is `build-opentelemetry`).

## Isolation
- Branch `feat/llm-provider-settings` from `master`, worktree `C:\wt\llmkeys`, database `AgentPlatformLlmKeys`, ports 84xx. Follow `CLAUDE.md`, including `AGENTPLATFORM_TEST_DATABASE`, `MSBUILDDISABLENODEREUSE=1` and `dotnet build-server shutdown`.
- Run specialists in the foreground, one at a time; never leave background work you then wait on.
- Status docs not edited on the branch; ready-to-paste blocks in the report. Help pages edited on the branch.
