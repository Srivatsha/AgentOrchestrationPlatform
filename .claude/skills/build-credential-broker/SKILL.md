---
name: build-credential-broker
description: Tier 2 — the narrowly-scoped policy layer in front of Vault/CyberArk that issues and revokes short-lived, run-scoped credentials.
---

# Build: Credential Broker

## Tier & dependencies
- Tier: 2 (parallel with other Tier 2 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`
- Blocks: `build-agent-runtime` (calls this for every session), `build-agent-runner-executor` (indirectly, via Runtime)

## Source of truth
- `planning/component-technical-specification.md` §11 — `IPolicyEvaluator`, `ISecretBackend`, `ICredentialBroker`, full contracts
- `planning/data-model-specification.md` §4.5, §8.5 — the `security.CredentialAuditLog` table this owns
- Blueprint decision on record: this is deployed as its **own service**, reachable only from the execution-plane network segment — never co-located with `build-web-api-gateway`

## Scope
The full issue/audit/revoke lifecycle for run-scoped credentials, backed by an `ISecretBackend` adapter over Vault or CyberArk. This service does not replace Vault/CyberArk — it decides *whether* a request is allowed and records that it happened; the backend does the actual secret minting.

## Deliverables
- [ ] `IPolicyEvaluator.EvaluateAsync` — checks the run is actually `Running` (query `execution.RunHistory`, never trust the caller's self-reported state), checks the requested scope against `registry.CredentialScopeDeclarations` for that run's workflow version, checks the tenant's `TenantQuotas.MaxCredentialLeasesPerHour`
- [ ] One `ISecretBackend` adapter (Vault or CyberArk, per whichever the org already runs) issuing short-TTL dynamic secrets
- [ ] `ICredentialBroker.RequestAsync` / `RevokeAsync` composing the above, with an audit log write (`security.CredentialAuditLog`) before the response returns to the caller — not asynchronously after
- [ ] Deployment config enforcing network isolation from the Web API's ingress path

## Definition of done
- [ ] A `Deny` decision never issues a credential regardless of caller retries — test this explicitly, including a retry-storm scenario
- [ ] Every issuance and revocation has a corresponding audit row before the caller sees a response
- [ ] Policy evaluation runs even for callers on the trusted internal network — no network-location shortcut exists in the code path
- [ ] Chaos test per the component spec: kill the Broker process immediately after issuance, before the caller's session opens — confirm the backend's own TTL still expires the credential without the Broker's help
- [ ] TTL defaults to the shortest value covering a typical session, with a hard maximum enforced regardless of what a caller requests

## Do not
- Do not deploy this in the same process or network segment as `build-web-api-gateway` — that placement was explicitly rejected in the blueprint for blast-radius reasons
- Do not let application code call the Vault/CyberArk SDK directly anywhere outside this service's `ISecretBackend` adapter
