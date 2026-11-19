# ADR 0003: Vault-backed secrets through one seam

<!-- File: 0003-vault-secrets.md. Architecture decision record for build-vault-secrets: how every platform secret is read through one port
     (IPlatformSecretProvider), how the vault is chosen by configuration, what production refuses, and how the Credential Broker shares the
     adapters. Follows the numbering of ADR 0001 and 0002 (the brief named docs/architecture/adr-vault-secrets.md; the existing convention is
     docs/architecture/decisions/NNNN-name.md, so this record lives here). -->

- **Status:** Implemented on `feat/vault-secrets`, awaiting Security Architect sign-off and owner merge approval.
- **Source of truth (owner, 2026-11-18, connector framework escalation E3):** "Any keys and secrets will be stored in the credential vault and retrieved. If we need to replace the vault in the backend, no code changes are needed except pointing to a new vault provider."
- **Related:** `docs/secrets.md` (operator guide), ADR 0001 (artifact store and encryption), spec sections 11 (Credential Broker), 20 (identity), 22 (service tokens).

## 1. Decision in one paragraph

Platform code reads secrets only through `IPlatformSecretProvider` (Secrets.Application). The provider caches, refreshes and reports rotations, and sits in front of one `ISecretStore` adapter chosen by `Secrets:Provider` (HashiCorp, AzureKeyVault, CyberArkConjur, Development). Each adapter is its own project over plain `HttpClient`, with no vault SDK. Outside Development a host refuses to start unless a vault provider is configured and no secret sits in configuration from any source. The Credential Broker builds its `ISecretBackend` from the same adapters on a separate path prefix, and the Platform API still has no path to the Broker.

## 2. Structure

| Project | Role | References |
|---|---|---|
| `AgentPlatform.Secrets.Domain` | `SecretName` (allow-pattern, no traversal), `SecretValue` (redacted `ToString`), typed exceptions | nothing |
| `AgentPlatform.Secrets.Application` | `IPlatformSecretProvider`, `ISecretStore`, `ISecretLeaseStore`, `PlatformSecretProvider` (cache, refresh, staleness, `Rotated`), `SecretKeyRing`, `SecretNames`, `SecretsOptions`, HTTP helpers | Domain |
| `AgentPlatform.Secrets.Adapters.HashiCorpVault` / `.AzureKeyVault` / `.CyberArkConjur` / `.Development` | one vault's REST shape each | Secrets.Application |
| `AgentPlatform.Secrets.Infrastructure` | `AddPlatformSecrets`, `AddBrokerSecretStore`, `SecretStoreFactory` (the one switch), `ProductionSecretGuard`, `SecretsHostedService`, `VaultConfigOverlay` | Application and the four adapters |

Only a host's `Program.cs` imports `Secrets.Infrastructure` (architecture test).

## 3. Decisions and alternatives

**3.1 Plain HTTP, no vault SDK (owner: avoid hard-to-replace libraries).**
- Chosen: `HttpClient` against each vault's documented REST API. The three REST surfaces we need are small (read, read a version, list versions, log in).
- Alternative: the vendor SDKs (VaultSharp, Azure.Security.KeyVault.Secrets and Azure.Identity, the CyberArk Conjur client). Rejected: each pulls a large dependency graph, each is a hard-to-replace library in a locked-down enterprise network, and Azure.Identity in particular hides the token flows we must be able to audit.
- SDK justification: none used. A test fails the build if any project references a vault SDK package.

**3.2 CyberArk: Conjur REST, CCP deferred.**
- Conjur has a documented REST API, versioned variables (`?version=N`) and workload identity authenticators (JWT and Kubernetes), which are exactly what "workload identity first" needs.
- The Central Credential Provider (CCP) returns only the current value and needs client certificates, so it can serve neither version reads (rotation) nor the workload identity preference. CCP is explicitly deferred; if an enterprise needs it, it is one more adapter project.

**3.3 Vault Agent sidecar (rejected as the mechanism, still compatible).**
- A sidecar that renders secrets to files would put values on disk and in configuration, which the production guard refuses, and it is HashiCorp specific.
- It stays usable for one narrow job: it can write the Vault token to a file that `LlmGateway:Vault:TokenPath` and the HashiCorp adapter read (the adapter itself logs in with Kubernetes or AppRole and needs no sidecar).

**3.4 One key ring wire format.** The vault stores `{"active":"<id>","keys":{"<id>":"<base64, 32 bytes>"}}` in a single secret, the same for every vault. `SecretKeyRing` (Application) parses and validates it (32 non-zero bytes, id of 1 to 100 safe characters, active id present). Adapters never parse it. Rotation is: write a new version with the new key added and made active, keeping the old ids.

**3.5 Caching and failure behaviour.**
- Read at host start by `SecretsHostedService` (it fails the host when a required secret is missing, unreadable or an invalid ring).
- Cached in memory; re-read when older than `Secrets:RefreshInterval` (default 5 minutes, minimum 10 seconds), and by the service on that interval.
- A failed refresh serves the last good value (a warning with no value, key id, name or path) for up to `Secrets:MaxStaleness` (default 1 hour), then calls fail with `SecretStaleException`. After a failure the next attempt waits 10 seconds (the circuit breaker). A per-request timeout (`Secrets:RequestTimeout`, default 10 seconds) is in each adapter.
- Polly is not used: the existing breaker libraries are not needed for a cache that already degrades gracefully, and the owner prefers fewer libraries.

**3.6 Rotation without a restart.** `PlatformSecretProvider.Rotated` fires when a refresh sees a new version. The artifact `KeyRing` (`ReplaceWith`, one atomic snapshot) and the LLM `AesGcmProviderKeyCipher` (`ReplaceRing`) swap their rings in place; `ServiceTokenIssuer` compares the key version on each mint. Old ids stay in the ring, so existing ciphertext still decrypts; the existing re-wrap and re-encrypt maintenance commands then move rows to the new key.

**3.7 Authentication to the vault, in order of preference.**
1. Workload identity (no stored secret): HashiCorp Kubernetes auth (service account JWT file), Azure workload identity federation (a client assertion from `AZURE_FEDERATED_TOKEN_FILE`, never a client secret) or managed identity (IMDS or `IDENTITY_ENDPOINT`), Conjur JWT authenticator.
2. A credential read from a mounted file: HashiCorp AppRole (the secret id is read from `SecretIdPath`, never from configuration or an environment value).
3. Development only: a static HashiCorp token, a Conjur API key, the Development adapter (user secrets). The adapters refuse these outside Development.
TLS validation is always on; there is no insecure-skip option. Addresses must be https (plain http only to a loopback host).

**3.8 Production guard.** `ProductionSecretGuard` runs at start in every host that calls `AddPlatformSecrets`, `AddBrokerSecretStore` or `VaultConfigOverlay.Overlay`. Rules are in `docs/secrets.md`. Values fetched from the vault at start into configuration (connection strings, the user-token signing key, the Runner public key, OTLP headers) are overlaid in a configuration provider the guard skips, so legitimate vault-sourced settings do not trip it, while the same setting from any other source does.

**3.9 The Credential Broker.**
- `StoreBackedSecretBackend` (Broker.Infrastructure) implements the unchanged `ISecretBackend` over the same adapters, built with the `Secrets:Broker:<adapter>` overrides so it has its own path prefix (and may have its own identity).
- A lease-capable store (HashiCorp, `ISecretLeaseStore`) issues and revokes real dynamic leases, with the granted lifetime clamped to the requested TTL. A static vault (Azure, Conjur) holds the credential as `credentials/<target>/<scope>`; issuing proves it exists and creates a lease that expires at the Broker's TTL.
- The in-memory backend is registered only in Development; any other environment without a store refuses to start.
- Lease rules, scoping, TTL clamping and audit (`CredentialBrokerService`, policy evaluation) are untouched. The old Vault-shaped `VaultHttpSecretBackend` was folded into the HashiCorp adapter's lease capability and removed, so no code outside an adapter builds Vault requests for the Broker.

**3.10 The Platform API never reaches the Broker (finding fixed).** The Gateway, composed into the Platform API, called `AddAssetsService`, which registered an HTTP client for the Broker with the default base address `http://localhost:8443`. No Platform API route used it, but it broke the network rule. `AddAssetsService(configuration, credentialBrokerReachable: false)` now registers `UnreachableCredentialBrokerClient` (no HttpClient, no address; any call fails closed) and the Gateway passes `false`. Architecture and host tests prove it.

**3.11 Documented exception.** The LLM Gateway keeps its existing per-tenant provider-key Vault path (`VaultHttpProviderKeyVault`, `LlmGateway:Vault`) because the brief requires it to keep working. It is the one place outside an adapter that knows Vault's REST shape. Outside Development it must authenticate through `LlmGateway:Vault:TokenPath` (a mounted file); the static `Token` is refused by the guard. A later chunk can move that path behind `ISecretStore` write support.

## 4. What moved behind the seam (sweep results)

| Secret | Logical name | Development behaviour | Seam behaviour |
|---|---|---|---|
| Artifact key-encryption keys | `artifacts/kek-ring` | `Artifacts:Encryption:*` as before | ring from the provider, rotated in place |
| S3 static keys | `artifacts/s3-access-key`, `artifacts/s3-secret-key` | `Artifacts:S3:*` as before | workload identity first, then vault-held keys |
| LLM provider-key KEKs | `llm/provider-kek-ring` | `LlmGateway:ProviderKeys:*` as before | ring from the provider, rotated in place |
| Runner service-token private key | `service-auth/runner-private-key` | generated into git-ignored folder as before | read by the Runner only, version checked on every mint |
| Runner public key | `service-auth/runner-public-key` | `ServiceAuth:PublicKeyPath` as before | overlaid as `ServiceAuth:PublicKeyPem` (the Platform API never gets the private key) |
| Database credentials | `db/<component>-connection` (`platform`, `runner`, `tenancy`, `durable-task`, `broker`) | integrated security as before | whole connection string from the vault when it carries a password |
| User-token signing key (dev issuer) | `auth/user-token-signing-key` | `Jwt:SigningKeyBase64` as before | overlaid |
| OTLP exporter headers | `observability/otlp-headers` | `Observability:Otlp:Headers` as before | overlaid |
| Broker customer credentials | `credentials/<target>/<scope>` (Broker prefix) | in-memory backend | `StoreBackedSecretBackend` |
| LLM per-tenant Vault token | n/a (own path) | `LlmGateway:Vault:Token` | `LlmGateway:Vault:TokenPath` |

Checked and found to hold no secret: `SmtpEmail` (host, port, from address only), the webhook trigger (stores a hash), `ServiceAuth` issuer, audience and client id, CORS origins.

## 5. Adding a fifth vault

1. Add `AgentPlatform.Secrets.Adapters.<Vault>` referencing only `Secrets.Application`, implementing `ISecretStore` (and `ISecretLeaseStore` if the vault issues dynamic leases). Map the typed failures with `SecretHttp`.
2. Reference it from `Secrets.Infrastructure` and add one case to `SecretStoreFactory.Create`.
3. Add its contract harness to `AdapterContractTests.cs` (a fake over the vault's REST shape; the abstract contract runs unchanged) and a name for `SecretsOptions`.
4. Document its settings in `docs/secrets.md`. No consumer changes.

## 6. Security review points

- OWASP: A01 (server-side only; no secret reachable by an API route), A02 (no secret in a log, span, exception message or ToString), A03 (names validated by allow-pattern; versions parsed as integers or hex; lease roles URL-escaped), A04 (the Platform API to Broker boundary fixed rather than bypassed), A05 (Development adapters and static credentials refused elsewhere; deny by default), A06 (no new third-party package), A07 (one set of vault auth methods, all workload identity first), A08 (the key ring is parsed and validated before use), A09 (refresh failures logged by count and exception type only), A10 (vault and token addresses are configured, validated https, never request-supplied).
- Needs the Security Engineer's review: `ProductionSecretGuard` rules and allowlist, the vault login code of each adapter, `ServiceTokenIssuer` key handling, `VaultConfigOverlay` (secrets enter `IConfiguration` for the connection string, the signing key and OTLP headers; the guard still checks every other source).

## 7. Review items deferred (Security Engineer review, revision 1)

Closed in revision 1: VS-01 to VS-06, VS-09, VS-14, VS-16 (see `docs/architecture/threat-model-vault-secrets.md` for the code and test of each). Closed in revision 2 (owner decisions, 2026-11-18): VS-08 and VS-15, below. The rest are deliberately deferred, not forgotten:

- **E1** Credential Broker caller authentication and lease ownership: **closed (2026-11-18) in `build-connector-credentials`**, on branch `feat/connector-credentials` (not yet merged). Every Broker route needs a signed Runner assertion with the Broker audience and a `svc.credentials.*` permission; leases are recorded before they are returned and revoke checks the record (threat model CC-01 to CC-13, CC-19 to CC-21).
- **VS-08** key ring downgrade on refresh: **closed (rev 2).** `KeySetChangePolicy` (`VersionedKeySet.cs`), applied by `PlatformSecretProvider.Accept` to every key set; tests `RefreshRefusalTests`, `SecretHealthHttpTests`. See section 8.
- **VS-15** overlaid values and static S3 keys are read once: **closed (rev 2)** for the keys that matter: two keys (primary and secondary) with a no-restart three-step rotation for the artifact and LLM KEK rings, the user-token key and the Runner key pair; tests `RotationProcedureTests`. Connection strings, OTLP headers and S3 static keys still need a restart and are documented as such.
- **VS-10** the environment name is the single switch for every relaxation: deferred to the deployment chunk (owner: DevOps Dev).
- **VS-11** HashiCorp lease role, static credential names without a tenant, Vault role TTLs above the Broker clamp: **closed (2026-11-18) in `build-connector-credentials`** (branch `feat/connector-credentials`, not yet merged), except the TTL check. Role `t<tenant>_<target>_<scope>` and static name `credentials/<tenant>/<target>/<scope>` (CC-14, CC-15); segment validation before any vault call (CC-F10); the TTL clamp in the Broker (CC-16); a lease whose record or audit write fails is revoked at once (CC-17). Still open: the vault role's own `max_ttl` is an operator rule, not checked in code (CC-F07), and an orphaned vault lease after a crash ends only with the vault TTL.
- **VS-12** fail-open defaults when the seam state is missing or the environment is null: deferred follow-up; correct in today's three hosts.
- **VS-13** HashiCorp re-login on every 403 (login amplification): deferred follow-up.

## 8. Key sets: generation, refusal and health (revision 2)

Every rotatable key secret is a **key set** with two keys, primary and secondary (like Azure storage keys). Wire format (JSON; every field after `keys` is optional and a missing one means "unknown or zero"): `{"active","generation","rotatedAt","retired":[ids],"createdAt":{id:ISO8601},"keys":{id:material}}`. Material is base64 of 32 bytes (the symmetric rings: artifact KEK, LLM KEK, user-token key) or PEM text (the Runner's private key set and the Platform API's public key set). A pre-ring single value (a plain base64 key or one PEM) still loads as the one-key set `legacy`, generation 0, and is reported as needing rotation.

A refreshed set replaces the last accepted one only if all of these hold, otherwise it is **refused** (the host keeps the last good set, logs a warning with no key id, name or path, and `ISecretHealth` says `RefusedRefresh` with the reason):
1. the generation did not go down (`GenerationRegressed`);
2. no key id kept its name with different material (`KeyMaterialChanged`);
3. a changed active id comes with a strictly higher generation (`UnannouncedActivation`);
4. every dropped id comes with a strictly higher generation, is named in `retired` (in the new set or the previous one), and was not the previous active id (`DroppedKeyInUse`);
5. the text parses (`InvalidRing`).
The first set a host reads is always accepted (a host must be able to start on what the vault holds).

`ISecretHealth` (Secrets.Application) reports per secret name `Ok`, `RotationNeeded` (only one key where two are expected: `SingleKeyOnly`; or a key older than `Secrets:Rotation:MaxAgeDays`, default 90, by its `createdAt`: `KeyTooOld`; a key without `createdAt` is of unknown age and is not flagged) or `RefusedRefresh`. Names and fixed strings only. The Platform API exposes it to tenant Admins at `GET /api/v1/admin/secret-health`.

Rotation procedure (details in `docs/secrets.md`): 1 regenerate the secondary (new id, old one in `retired`, generation up); 2 switch signing or encryption to it (active id changes, generation up); 3 after the change window regenerate the old primary (new id, old one in `retired`, generation up). Verification and decryption accept both listed keys at every step, with no restart: the Platform API swaps its user-token and Runner public key sets in place (`PlatformKeySetRefresher`).
