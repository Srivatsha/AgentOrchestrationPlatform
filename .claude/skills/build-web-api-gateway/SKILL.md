---
name: build-web-api-gateway
description: Tier 2 — the authenticated HTTP entry point for Console and Studio; enforces authn/authz/tenant scoping and delegates everything else.
---

# Build: .NET Web API (Control Plane Gateway)

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks) — code against `build-workflow-registry`'s and `build-approvals-hitl`'s interfaces, which are already fixed in the spec; do not wait for their full implementations to start
- Depends on: interfaces from `build-workflow-registry`, `build-approvals-hitl`; `build-multitenancy-library`
- Blocks: `build-console-ui`, `build-agent-studio-ui` (both consume this API's contract)

## Source of truth
- `planning/component-technical-specification.md` §3 — `IWorkflowRunService`, controller/service separation, full contracts
- Open decisions this chunk must make explicit, not default silently: identity provider (Entra ID / Okta / Keycloak), message-bus-vs-direct-DTF-client for run dispatch (see chat decision below)

## Scope
Chat decision on record: don't add a message bus up front. Start `StartRunAsync` calling the Durable Task Framework client directly to schedule a new orchestration instance — that alone gives durable, async dispatch that survives a Runner being temporarily down, without extra infrastructure. Revisit a pub/sub layer (Azure Service Bus, not Kafka) only if a second independent consumer needs to react to a lifecycle event the originating call doesn't know about.

## Deliverables
- [ ] `IWorkflowRunService.StartRunAsync` / `GetRunAsync`, tenant ID always resolved server-side from claims, never from the request body
- [ ] OpenAPI spec published from day one — this is the contract `build-console-ui` and `build-agent-studio-ui` build against, so publish it even before every endpoint is fully implemented
- [ ] `Idempotency-Key` handling on every write endpoint
- [ ] Health endpoint checking real dependencies (DB, Registry reachability), not just process liveness
- [ ] Policy-based authorization per endpoint, wired to whichever identity provider is chosen

## Definition of done
- [ ] API versioned from day one (`/api/v1/...`)
- [ ] Contract tests verify actual responses match the published OpenAPI spec — this is what keeps `build-console-ui`/`build-agent-studio-ui` from drifting silently
- [ ] Controller tests use a fake `IWorkflowRunService`; a separate integration test suite hits a real test database and a real (or emulated) DTF task hub
- [ ] Input validation rejects malformed payloads before they reach any application service

## Do not
- Do not put workflow business logic in a controller — it calls `IWorkflowRunService`
- Do not add a message bus to this chunk's dispatch path unless a concrete second consumer requiring pub/sub fan-out has actually been identified — see the scope note above
- Do not host the Credential Broker in this same process or network segment
