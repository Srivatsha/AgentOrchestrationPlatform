---
name: build-vault-secrets
description: Tier 10 — every key and secret comes from the approved vault through one seam, so replacing the vault is configuration only. The Credential Broker gets real vault backends, and a new platform secrets provider serves platform secrets (S3 keys, encryption keys, the service-token key, database credentials); workload identity first, user secrets only in Development.
---

# Build: Vault-Backed Secrets

## Tier & order
- Tier 10. **Order:** after `build-repo-restructure`, before `build-connector-credentials` and the data engines (they need credentials).
- Security depth: **full threat model**. Run by the **Security Architect**. Builders: **Backend Dev**, **DevOps Dev** (dev vault in compose, docs). **Security Engineer** and **QA Engineer**. At most two revision cycles.

## Source of truth: owner decision, 2026-11-18 (connector framework escalation E3)
"Any keys and secrets will be stored in the credential vault and retrieved. If we need to replace the vault in the backend, no code changes are needed except pointing to a new vault provider."

## Current state (verify at pre-start)
- **Credential Broker:**
  - `ISecretBackend` (`ISecretIssuer` + `ISecretRevoker`) in `CredentialBroker.Application`;
  - a Vault HTTP client exists and is tested against a mock;
  - dev runs use the in-memory backend.
- **LLM provider keys:** an optional Vault path through `IProviderKeyVault` (`VaultHttpProviderKeyVault`); otherwise AES-GCM with a key-encryption key from user secrets.
- **Platform secrets** come from user secrets or environment variables: artifact key-encryption keys (`Artifacts:Encryption:*`), the LLM key-encryption key, S3 static keys (Development), the Runner service-token key pair (generated in Development).
- **Network rule:** the Platform API never calls the Credential Broker; Broker leases are run-scoped.

## Deliverables
1. **One seam for platform secrets:**
   - `IPlatformSecretProvider` (Application layer): get a named secret, plus version and rotation metadata;
   - read at host start, cached in memory, refreshed on a schedule or on rotation;
   - never logged, never placed in telemetry.
2. **Vault adapters, one project each, chosen by configuration** (`Secrets:Provider`):
   - **HashiCorp Vault** (KV v2);
   - **Azure Key Vault**;
   - **CyberArk** (Conjur or CCP, decide at pre-start);
   - **Development** (user secrets).

   Call the vaults' REST APIs over HttpClient where practical, rather than adding heavy SDKs (owner: avoid hard-to-replace libraries). Only an adapter project knows its vault.
3. **The Credential Broker uses the same adapters** for its `ISecretBackend`, so one vault configuration serves customer credentials (run-scoped leases, unchanged rules) and platform secrets. The two stay separate logical paths: the Platform API uses the platform provider, never the Broker.
4. **Move every platform secret behind the seam:**
   - artifact key-encryption key ring and S3 static keys;
   - the LLM provider key-encryption key ring (keep the Vault provider-key path working);
   - the Runner service-token private key, with the Platform API getting only the public key;
   - database connection credentials where not using integrated or workload identity;
   - any other secret found by a sweep of appsettings and options classes.
5. **Order of preference, enforced:**
   - **Workload identity** wherever supported (S3 via IAM role, Azure managed identity, vault login via Kubernetes or AppRole auth), so no secret is stored;
   - otherwise **from the vault**;
   - user secrets **only in `Development`**.

   **Production refuses to start** if a secret-shaped setting comes from config or environment instead of the provider, extending the existing `NoCommittedArtifactSecrets` checks.
6. **Rotation:** key rings keep working: a new key version is picked up without a restart, and old versions stay readable for decryption.
7. **Dev experience:** an optional HashiCorp Vault dev container in docker-compose (off by default); `scripts/dev-services-up.ps1` keeps working with `Development` user secrets when no vault is configured; `docs/local-development.md` and a `docs/secrets.md` guide (switching providers is configuration only).

## Definition of done
- Each adapter is tested: the real HashiCorp Vault dev container when Docker runs; Azure and CyberArk against recorded or mock HTTP; state any gap honestly.
- Tests cover:
  - production start refusal;
  - rotation without restart;
  - never logging secrets;
  - the Platform API cannot reach the Broker;
  - switching providers by configuration with no code change, proven by running the same suites under two providers.
- The full AgentRunner suite passes (merge rule), plus every touched suite.
- Security Architect sign-off.

## Do not
- Do not let any code outside an adapter reference a vault SDK or API.
- Do not weaken Broker lease rules.
- Do not keep production secrets in config, environment or user secrets.

## Isolation
- Branch `feat/vault-secrets`, worktree `C:\wt\vault`, database `AgentPlatformVault`, ports 72xx (Broker test run on 8844 only if not in use). Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`.
