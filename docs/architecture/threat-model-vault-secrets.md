# Threat model: vault-backed secrets (`build-vault-secrets`)

<!-- File: threat-model-vault-secrets.md. Full threat model and security review record for build-vault-secrets (ADR 0003, Tier 10):
     the IPlatformSecretProvider seam, the four adapters (HashiCorp KV v2, Azure Key Vault, CyberArk Conjur, Development), the production
     secret guard, the configuration overlay, the Credential Broker's StoreBackedSecretBackend, the moved consumers (artifact and LLM key
     rings, S3 keys, the Runner service-token key, database connection strings, OTLP headers) and the Platform API to Broker network rule.
     Written by the Security Engineer during the mandatory review of branch feat/vault-secrets at 7d02d262. Findings are in section 5; each
     has a severity, a status and an OWASP Top 10 (2021) mapping. Other threat models live in docs/architecture/threat-models/; this one
     is at the path the chunk brief named. -->

- **Status:** review record, 2026-11-18, branch `feat/vault-secrets` at `7d02d262`. Re-review needed for any change to a control below.
- **Inputs read:** `.claude/skills/build-vault-secrets/SKILL.md`; ADR 0003; `docs/secrets.md`; every changed file under `src/Secrets`,
  `StoreBackedSecretBackend`, `CredentialBrokerServiceCollectionExtensions`, `CredentialEndpoints`, `CredentialBrokerService`,
  `ServiceTokenIssuer`, `ServiceKeyBootstrap`, `PlatformAuthentication.ValidateConfiguration`, `ArtifactSecretsSeam`,
  `ProviderKeyRingSeam`, `ProviderArtifactCredentialSource`, `S3Credentials`, `EnvelopeCrypto.KeyRing`, `AesGcmProviderKeyCipher`,
  `LlmGatewayServiceCollectionExtensions`, `PlatformTelemetryServiceCollectionExtensions`, the three host `Program.cs` files,
  `docker-compose.yml`, `scripts/dev-vault-seed.*`, `scripts/dev-services-up.ps1`, `tests/Shared/LoopbackVault.cs`.
- **Evidence run:** `dotnet test tests/AgentPlatform.Secrets.Tests` 145 passed, 2 skipped (no vault); re-run against a throwaway
  HashiCorp Vault 1.17 dev container on loopback port 7260: 147 passed, 0 skipped. A temporary probe test (not committed) confirmed
  VS-05 and VS-06 below. Greps over `git diff master..HEAD` for `Console.Write`, `AddConsole`, log calls, PEM headers and long base64
  found nothing new (the one base64 value is the public placeholder already in `appsettings.Development.json` on master).

## 1. Scope

In scope: the seam and its cache; the four adapters and their login code; `SecretStoreFactory`; `ProductionSecretGuard`;
`VaultConfigOverlay`; `SecretsHostedService`; the Broker's use of the adapters; every consumer moved behind the seam; the dev vault
container and scripts.

Out of scope: the Broker's policy evaluation and audit (unchanged by this chunk, but see VS-01 and E1, which this chunk makes live);
the LLM per-tenant provider-key Vault path beyond its token handling (documented exception, ADR 0003 section 3.11).

## 2. Assets

| Asset | Where it lives | Impact if disclosed or altered |
|---|---|---|
| A1 Runner service-token private key (`service-auth/runner-private-key`) | vault; Runner memory | mint a service token for any tenant: full `/internal/v1` access |
| A2 Artifact and LLM key-encryption key rings | vault; Runner and Platform API memory | decrypt every artifact and every tenant's LLM provider key |
| A3 Database credentials (`db/*-connection`) | vault; host `IConfiguration` | direct database access, tenant isolation bypassed |
| A4 User-token signing key (dev issuer) | vault; Platform API `IConfiguration` | forge user tokens (dev issuer only) |
| A5 Vault client tokens and login material (service account JWT, AppRole secret id, Azure assertion, Conjur token) | memory; mounted files | everything the host's vault identity can read |
| A6 Broker leases and customer credentials (`credentials/<target>/<scope>`, dynamic leases) | vault; Broker | access to customer systems; revocation of other runs' leases |
| A7 OTLP exporter headers | vault; host `IConfiguration` | write access to the telemetry backend |

## 3. Trust boundaries

- **TB1 Host to vault** (HTTPS; vault address from configuration).
- **TB2 Host to identity provider** (Kubernetes service account token file, Azure token endpoint or IMDS, Conjur authn-jwt).
- **TB3 Vault value into process memory** (cache, key ring snapshots, `IConfiguration` overlay).
- **TB4 Configuration sources into the host** (files, environment, command line, user secrets) and the production guard.
- **TB5 Process to logs, spans, metrics, exceptions.**
- **TB6 Runner to Platform API** (service tokens; private half in the Runner, public half in the Platform API).
- **TB7 Runtime or Runner to Credential Broker** (lease request and revoke), and **Platform API to Broker** (must not exist).
- **TB8 Developer machine** (dev vault container, scripts) **to production** (Development-only code paths).

## 4. STRIDE per trust boundary

### TB1 Host to vault
- **S (spoofed vault):** TLS validation is the platform default; no skip option exists (grep found no certificate callback anywhere).
  Addresses must be https, http only to loopback (`SecretHttp.RequireSecureAddress`). Closed, except: Azure `Authority` is not checked
  (VS-09).
- **T (tampered response):** responses are parsed defensively; key rings are validated (`SecretKeyRing.Parse`). A malicious or
  compromised vault cannot silently drop a key or change the active key: a refreshed ring must follow the rotation rules or it is
  refused and flagged (VS-08, closed). A writer who also raises the generation can still rotate, which is the vault's own authority.
- **I (token disclosure):** HashiCorp sends `X-Vault-Token`, which .NET keeps on an automatic redirect, so a 3xx from the vault
  address (or a load balancer in front of it) hands the token to the redirect host. Verified by probe (VS-06).
- **D (vault slow or down):** per-request timeout, stale-while-failing up to `MaxStaleness`, 10 second backoff, fail at start for
  required secrets. Closed. Unbounded response bodies are a minor residual (VS-14).
- **E (path or SSRF via names):** `SecretName` allows only `[a-z0-9-]` segments (no dots, percent, backslash); versions are parsed as
  integers or hex; mounts and prefixes are validated; Conjur ids are escaped. Closed. Lease role names are only URL-escaped (VS-11).

### TB2 Host to identity provider
- **S:** workload identity first (Kubernetes JWT file, Azure federated assertion or managed identity, Conjur authn-jwt); AppRole secret
  id only from a file. Static HashiCorp token and Conjur API key are refused outside Development by the adapters (tests in
  `GuardAndRegistrationTests.Adapters_RefuseUnsafeConfiguration`). Closed.
- **I:** the Azure federated assertion goes to `{Authority}/{tenant}/oauth2/v2.0/token`; `Authority` is configurable and not required
  to be https (VS-09).
- **D (login storms):** logins are single-flight per adapter; HashiCorp re-logs-in on every 403, including genuine policy denials
  (VS-13).

### TB3 Vault value into process memory
- **I:** `SecretValue` and `SecretKeyRing` print redacted; values are not cached on disk. The overlay puts A3, A4 and A7 into
  `IConfiguration`, where any code that dumps configuration would see them. No route or log dumps configuration today (grep for
  `GetDebugView` and `AsEnumerable` outside the guard found none). Accepted residual, see VS-15 (connection strings and OTLP headers still
  need a restart to change; the signing and encryption keys do not).
- **T (rotation and downgrade):** every key set (ring or PEM set) passes `KeySetChangePolicy` before it replaces the last accepted one: a
  lower generation, a changed active id without a higher generation, a dropped id that was not announced (or was the active key), and a
  key id that kept its name with new material are all refused; the host keeps the last good set, logs a warning with no id or path, and
  `ISecretHealth` reports `RefusedRefresh` (VS-08, closed). Conjur can miss rotations entirely (VS-03, closed).
- **Separation of A1 from the Platform API:** in code, the Platform API never asks for `service-auth/runner-private-key` and refuses
  a "public" key that contains `PRIVATE KEY` (`PlatformAuthentication.ValidateConfiguration`). But the provider will read any name
  under the host's prefix, so the real control is the vault policy of the Platform API's identity, which nothing documents (VS-02).

### TB4 Configuration into the host (the production guard)
- **Rule (a):** a provider is required outside Development. Closed (tests).
- **Rule (b):** a fixed key list. Closed for the listed keys (tests).
- **Rule (c) heuristic gaps:** verified by probe, each of these passes the guard today: `DurableTask:ConnectionString` holding
  `Password=`, `*:AccountKey`, `*:SigningKey`, `*:SecretKey`, `*:Passphrase`, `*:Credentials`, any value that is a PEM private key,
  and array leaves such as `Keycloak:ClientSecrets:0` (VS-05).
- **Overlay skip:** the guard skips providers of type `VaultOverlayConfigurationProvider` (internal sealed, so no other assembly can
  create one). The guard runs before the overlay is added and again in `AddPlatformSecrets`; a value for an overlaid key from any
  other source is still refused. Closed.
- **Single switch:** every relaxation (no guard, Development adapter, static vault tokens, in-memory Broker backend, generated
  Runner key) depends on the environment name alone (VS-10).
- **Fail-open defaults:** consumers pick the seam only when `SecretsSeamState` says Active; when `AddPlatformSecrets` was not called
  first they silently use legacy settings, and `AddCredentialBroker(environment: null)` treats null as Development (VS-12).

### TB5 Logs, spans, metrics, exceptions
- New log lines (4) carry counts and exception type names only. Exceptions carry fixed text (`NoSecretInLogsTests`). No new span
  attribute or metric label. The vault adapters use a raw `HttpClient` with no logging handler, so headers are never logged.
- Residual: inner exceptions are kept; an `IOException` from reading `JwtPath` or `SecretIdPath` names the file path, and a socket
  error names the vault host. Paths and hosts are configuration, not secrets. `SecretName.ToString()` returns the logical name and
  calls it "safe in a diagnostic", which contradicts `docs/secrets.md` ("no logical name is logged"); nothing logs it today (VS-16).
- Broker revoke audit text includes `ex.Message`; secret exceptions have fixed messages. Closed.

### TB6 Runner to Platform API (service tokens)
- **S:** the Runner reads A1 from the provider and re-checks the version on each mint (`ServiceTokenIssuer.LoadKey`); RSA 2048 or
  more; a PEM without the private half is refused. The Platform API gets only the public key and refuses private material. Closed in
  code; A1 separation at the vault is VS-02.
- **D (rotation):** the Runner holds a private key SET (primary and secondary) and signs with the active one, re-checked on each mint;
  the Platform API holds the matching public key SET, accepts a service token from either listed key, and swaps the set without a
  restart (`PlatformKeySetRefresher`, `ServiceVerificationKeys`). The three-step procedure in `docs/secrets.md` therefore has no outage
  (VS-15, closed). A key that is not listed is refused.

### TB7 Credential Broker
- **Platform API to Broker:** `AddAssetsService(..., credentialBrokerReachable: false)` registers `UnreachableCredentialBrokerClient`
  (no HttpClient, no address); architecture and host tests prove it. Closed.
- **E/D (revoke with a caller-supplied lease id):** `POST /credentials/revoke` rebuilds the lease from the request body, and
  `StoreBackedSecretBackend.RevokeAsync` passes `BackendLeaseId` straight to Vault `PUT v1/sys/leases/revoke`. With the in-memory
  backend this was harmless; with the HashiCorp lease store it lets any caller that can reach the Broker revoke any Vault lease the
  Broker's identity may revoke, including other runs' and other tenants' leases (VS-01). The Broker has no caller authentication and
  keeps no lease table, which is a spec-level gap (E1).
- **T (scope confusion):** the HashiCorp lease role is `ScopeName` alone; `TargetType` is ignored, so `Salesforce/admin` and
  `Snowflake/admin` share the Vault role `admin`. Static credentials are named `credentials/<target>/<scope>` with lower-casing, so
  scopes that differ only in case share one secret, and the name has no tenant (VS-11).
- **Defence in depth on TTL:** the Broker clamps its own lease record, but the Vault lease lives for the Vault role's `default_ttl`,
  so the backend TTL backstop can be longer than the Broker's maximum (VS-11).
- **Separation of Broker and platform paths:** the Broker builds its store with `Secrets:Broker:<adapter>` overrides, but nothing
  refuses a Broker store that ends up with the same prefix and identity as the platform provider (VS-02).

### TB8 Development to production
- Development adapter, static tokens and the in-memory Broker are refused outside Development (tests). The dev vault is opt-in,
  loopback-bound and in memory, with a throwaway root token; the seed scripts write random values only to the vault. Closed, apart
  from the single-switch residual (VS-10).

### Supply chain
- No vault SDK; `ArchitectureTests.NoVaultSdkPackage_IsReferenced` and `VaultRestShapes_AppearOnlyInAdapters_ExceptTheDocumentedLlmGatewayPath`
  enforce it. No new third-party package. Closed. Docker image `hashicorp/vault:1.17` is a tag, not a digest (dev only).

## 5. Findings

Severity: **High** exploitable with a realistic precondition; **Medium** exploitable with a stronger precondition or a broken
security property; **Low** hardening. "Blocking" means it must be fixed before Post-Completion approval.

| ID | Severity | Finding | Fix | Status | OWASP |
|---|---|---|---|---|---|
| VS-01 | High, blocking | Broker revoke sends a caller-supplied `BackendLeaseId` to Vault `sys/leases/revoke` (`CredentialEndpoints` `/credentials/revoke`, `StoreBackedSecretBackend.RevokeAsync`, `HashiCorpVaultSecretStore.RevokeLeaseAsync`). Any Broker caller can revoke any lease the Broker identity can revoke. | In the HashiCorp adapter, accept only `^<LeaseMount>/creds/<role>/[A-Za-z0-9]+$`, with the role taken from the lease's own scope (pass the role into `RevokeLeaseAsync`), and use the path form `PUT v1/sys/leases/revoke/<lease id>` so the Vault policy can be limited to `sys/leases/revoke/<LeaseMount>/creds/*`. Add a test that a foreign or malformed lease id is refused with no vault call. The root cause is E1. | Closed (rev 1): `HashiCorpVaultSecretStore.RevokeLeaseAsync(role, leaseId)`, `StoreBackedSecretBackend.RevokeAsync`; test `Revoke_RefusesAForeignOrMalformedLeaseId_WithNoVaultCall` | A01, A04 |
| VS-02 | High, blocking | Runner private key separation (A1) and Broker or platform separation rest only on vault policies, and nothing documents them. With the documented defaults (one `PathPrefix`, one role) the internet-facing Platform API can read `service-auth/runner-private-key`, so code execution in the Platform API yields a service-token signer. | `docs/secrets.md`: add a "Vault identities and policies" section: one identity per host (Platform API, Runner, Broker); example HashiCorp policy, Azure RBAC per secret (or separate vaults) and Conjur permits; the Platform API must not be able to read `service-auth/runner-private-key`; the Broker reads only its own prefix and lease mount. In code: outside Development, `AddBrokerSecretStore` refuses an effective Broker prefix equal to the platform prefix (test). Hardening: a per-host name allowlist in the provider. | Closed (rev 1): `docs/secrets.md` "Vault identities and policies"; `SecretsServiceCollectionExtensions.AddBrokerSecretStore`; tests `BrokerPrefixSeparationTests` | A01, A05 |
| VS-03 | Medium, blocking | Conjur rotation can be missed: `ConjurSecretStore.GetAsync` labels the value `latest` when the resource metadata read fails (403 when the host has `execute` but not `read`), and reads value and metadata in two calls. `PlatformSecretProvider.GetKeyRingAsync` and `ServiceTokenIssuer` reuse the old key when the label is unchanged, so a rotated (for example compromised) key stays in use until restart. | When metadata is unavailable, label the version with a truncated SHA-256 of the value (for example `h:<16 hex>`); otherwise read metadata before and after the value and retry on mismatch. Test with the fake Conjur returning 403 on `resources/`. | Closed (rev 1): `ConjurSecretStore.GetAsync`; tests `ConjurVersionLabelTests` | A02, A04 |
| VS-04 | Medium, fix this cycle (functional) | OTLP headers from the vault never reach the exporter in the Platform API and the Broker: `AddPlatformTelemetry` binds `ObservabilityOptions` eagerly and runs before `VaultConfigOverlay.Overlay` in both `Program.cs` files. The guard then refuses headers from any other source, so OTLP authentication is impossible there in production. Not a leak. | Move the overlay above `AddPlatformTelemetry` in `src/PlatformApi/AgentPlatform.PlatformApi/Program.cs` and `src/CredentialBroker/AgentPlatform.CredentialBroker.Api/Program.cs` (the Runner already has the right order); add a host test. | Closed (rev 1): overlay moved above telemetry in the Platform API and Broker `Program.cs`; test `VaultOtlpHeadersHostTests` (Broker host) | A05 |
| VS-05 | Medium | Guard heuristic gaps (verified by probe): `DurableTask:ConnectionString` with `Password=`, leaves ending `AccountKey`, `SigningKey`, `SecretKey`, `Passphrase`, `Credentials`, PEM private key values, array leaves (`...:ClientSecrets:0`). | Apply the password rule to any key whose leaf ends in `ConnectionString`; add the suffixes `Key` (allowlisting known non-secret `*Key` names), `Passphrase`, `Credential`, `Credentials`, `ConnectionString`; refuse any value containing `PRIVATE KEY-----`; check the parent segment when the leaf is a number. | Closed (rev 1): `ProductionSecretGuard`; tests `GuardWideningTests` | A05, A02 |
| VS-06 | Medium | Vault token forwarded on redirect (verified by probe): `SecretStoreFactory` builds `SocketsHttpHandler` with automatic redirects on, and .NET keeps `X-Vault-Token` across a redirect. | `AllowAutoRedirect = false` in `SecretStoreFactory.Create`; a 3xx then maps to "unavailable". Test with a loopback listener returning 307. | Closed (rev 1): `SecretStoreFactory` (`AllowAutoRedirect = false`); test `NoRedirectTests` | A02, A07 |
| VS-07 | Spec, escalated | See E1. | | Escalated | A01, A07 |
| VS-08 | Medium | Key ring downgrade: a refresh accepts any new ring, including one that drops old ids (old ciphertext becomes undecryptable) or makes an old or foreign key active; disabling the newest Azure version reverts "current" to an older one. | Refuse (keep the last ring, warn) a ring that drops ids the previous ring held or whose active id was retired; for numeric versions refuse a lower version than the cached one. Emit a value-free rotation event for audit. | Closed (rev 2, owner decision; hardened in cycle 3): `KeySetChangePolicy` (generation, announced drops, no silent active change, material unchanged) applied in `PlatformSecretProvider.Accept` for the artifact and LLM rings, the user-token key and the Runner key sets; `ISecretHealth` and `GET /api/v1/admin/secret-health` flag `RefusedRefresh`; tests `RefreshRefusalTests`, `SecretHealthHttpTests`. The value-free audit event is the warning log plus the status. Cycle 3 closed the remaining bypasses: (B1) the new active id must already be listed in the previous set (`UnlistedActivation`), the active id may not be retired (`ActiveKeyRetired`), a retired id may not return (`RetiredKeyReturned`), tests `KeySetChangePolicyHardeningTests`, the two bypass scenarios and the `NewKeyAddedAndActivated` case of `RefreshRefusalTests`; a generation jump above `KeySetChangePolicy.MaxGenerationStep` (1000) or near `int.MaxValue` is refused (`GenerationOutOfRange`), test `AnOutOfRangeGeneration_IsRefused_AndANormalRotationStillSucceeds`; the provider no longer accepts a set its consumer cannot load (`IPlatformSecretProvider.RegisterKeySetValidator`, registered by `ServiceTokenIssuer` for the private set and by `PlatformKeySetRefresher` via `ServiceVerificationKeys.CanLoad` for the public set), and the issuer keeps its last good key if an import still fails, tests `ABadPemRefresh_KeepsMintingWithTheLastGoodKey_AndHealthShowsRefused`, `TheIssuer_KeepsItsLastGoodKey_WhenANewActivePemFailsToImport`, `APublicSetHoldingAPrivatePemOrJunk_IsRefused_ByTheConsumersCheck`; `RefusedRefresh` now clears when the vault returns to the accepted version or a valid newer one is accepted, tests `RefusedRefresh_Clears_WhenTheVaultReturnsToTheAcceptedVersion`, `RefusedRefresh_Clears_WhenAValidNewerVersionIsAccepted`. Residual (accepted): secret-health is visible to every tenant's Admin (`personas.manage`) because the secrets are the host's, not a tenant's; a platform-operator permission comes later | A08, A02 |
| VS-09 | Low | Azure `Authority` is not validated: an http authority would send the federated assertion in clear. | `SecretHttp.RequireSecureAddress(options.Authority, ...)` and require https in the constructor; test. | Closed (rev 1): `AzureKeyVaultSecretStore` constructor; test `AzureAuthorityTests` | A02, A05 |
| VS-10 | Low | The environment name is the single switch for every relaxation; `ASPNETCORE_ENVIRONMENT`/`DOTNET_ENVIRONMENT=Development` in a production deployment turns the guard off and allows static tokens, the Development adapter, the in-memory Broker and key generation. | Deployment manifests must pin the environment; optionally refuse Development when `KUBERNETES_SERVICE_HOST` is set unless an explicit dev opt-in is present. | Deferred to the deployment chunk (owner: DevOps Dev) | A05 |
| VS-11 | Low (pre-existing semantics, now live) | HashiCorp lease role ignores `TargetType`; static names lower-case and carry no tenant; the Vault lease outlives the Broker's clamp (role `default_ttl`); a lease issued at Vault is orphaned if the audit write then fails; the role is only URL-escaped (`.` and `..` pass). | Role `<target>-<scope>` validated against `^[a-z0-9-]+$`; document that each Vault role's `default_ttl` and `max_ttl` must not exceed the Broker's `MaxTtl`; revoke on audit failure. Tenant in the name follows E1. | Deferred to `build-connector-credentials` (owner: Backend Dev) | A01, A04 |
| VS-12 | Low | Fail-open defaults: consumers use legacy settings when `SecretsSeamState` is missing; `AddCredentialBroker(environment: null)` means Development. Correct in today's three hosts. | Outside Development, throw when the seam state is missing; make `environment` required; an architecture test that each host calls `AddPlatformSecrets` before component registration. | Open, follow-up (Backend Dev) | A05 |
| VS-13 | Low | HashiCorp re-logs-in on every 403, including real policy denials (login amplification); token and expiry fields are written outside the gate. | Re-login only when the token is known to be expired or on a "permission denied" with a token older than its lease; write token and expiry as one immutable pair. | Open, follow-up | A04 |
| VS-14 | Low | Response bodies from vault, IMDS and token endpoints are read without a size limit. | Cap reads (for example 1 MiB) in `SecretHttp`. | Closed (rev 1): `SecretHttp.MaxResponseBytes`; test `ResponseCapTests` | A04 |
| VS-15 | Low (docs) | Overlaid values (connection strings, signing key, public key, OTLP headers) and S3 static keys are read once; rotating them needs a restart. The Platform API supports one service public key, so "run both keys during the change window" in `docs/secrets.md` is not possible. | Document restart-required secrets; fix the rotation text, or add a second accepted public key later. | Closed (rev 2, owner decision): two keys, primary and secondary, for every rotatable secret with a verifier or decryptor side (artifact and LLM KEK rings, user-token key, Runner key pair); the Platform API accepts both Runner public keys and both user-token keys and follows the vault without a restart (`PlatformKeySetRefresher`, `UserSigningKeys`, `ServiceVerificationKeys`); the `docs/secrets.md` rotation section is the three-step procedure; tests `RotationProcedureTests`. Still restart-required, and documented as such: connection strings, OTLP headers, S3 static keys | A05 |
| VS-16 | Low (docs) | `SecretName.ToString()` returns the logical name and is described as safe in diagnostics, contrary to `docs/secrets.md`. Inner exceptions may name file paths and the vault host. | Align the doc and the comment (logical names are not secrets, but are not logged). | Closed (rev 1): `SecretName.ToString()` is redacted; test `SecretNameRedactionTests` | A09 |

### Closed controls (with evidence)

| Control | Evidence |
|---|---|
| Production refuses no provider, a Development provider, listed secret keys and password connection strings | `ProductionSecretGuardTests` (rules a, b, c), `Production_RefusesToStart_WithoutAProvider_OrWithSecretsInConfig` |
| Static tokens, API key and Development adapter refused outside Development | `Adapters_RefuseUnsafeConfiguration`, `Overlay_IsInactiveInDevelopment_AndGuardedInProduction` |
| No secret, key id, name or path in logs or exception text | `NoSecretInLogsTests` (3 tests) |
| Rotation without restart (HashiCorp, Azure, fakes; real Vault for the KV contract) | `RotationTests` (4), `Issuer_ReadsThePrivateKeyFromTheProvider_AndFollowsRotation`, `RealHashiCorpVaultTests` (run against the dev container in this review) |
| Same consumer suite under every provider | `ProviderSwitchTests.SameConsumerSuite_RunsUnderEveryProvider`, `SameConsumerSuite_RunsAgainstTheRealVault` |
| Platform API cannot reach the Broker | `ArchitectureTests` (3 Broker tests), `SecretsSeamHostTests` |
| No vault SDK; vault REST only in adapters (plus the documented LLM path) | `ArchitectureTests.NoVaultSdkPackage_IsReferenced`, `VaultRestShapes_AppearOnlyInAdapters_ExceptTheDocumentedLlmGatewayPath` |
| Broker fails closed when the vault is missing or refuses; TTL clamped | `BrokerAndConsumerTests` (5) |
| Platform API refuses private material as its "public" key | `PlatformAuthentication.ValidateConfiguration` (pre-existing) |
| TLS validation never disabled | grep: no certificate validation callback or `DangerousAcceptAny` in `src` or `tests` |
| No committed key material | `git diff master..HEAD`: no PEM header, no new base64 key; `.dev-keys/` ignored |
| A refreshed key set that drops or silently changes a key is refused, the last good set stays, the status flag is raised (VS-08) | `RefreshRefusalTests` (refusal cases, last good kept, status, no id or key in the log), `ArtifactAndLlmConsumers_KeepTheLastGoodRing_WhenARefreshIsRefused`; cycle 3: `KeySetChangePolicyHardeningTests`, `ProviderHardeningTests` |
| Two keys with the three-step rotation, no restart (VS-15) | `RotationProcedureTests` (artifact ring, user-token key with the real validation parameters, Runner key pair with the real issuer), `LegacySingleValues_StillLoad_AndAreFlagged` |
| The dev seed script keeps secret values off the process argument list (cycle 3) | `scripts/dev-vault-seed.sh` `put_secret` sends the body through stdin (`--data-binary @-`) |
| Secret-health route is Admin-only and value-free | `SecretHealthHttpTests`; `SecretHealthController` (user policy `personas.manage`) |

## 6. Escalations (spec level)

- **E1 Credential Broker caller authentication and lease ownership.** The Broker's endpoints authenticate no caller and keep no lease
  table; `/credentials/revoke` trusts the whole lease from the request body. Spec section 11 relies on network isolation alone. With
  real vault leases this is exploitable (VS-01 is the chunk-level mitigation, not the fix). Proposed: service-token authentication
  on Broker routes (`svc.*` permission), and a persisted lease record so revoke looks up `BackendLeaseId` by the Broker's own
  `LeaseId` and checks the run. Route to the owner through the Architect. **Status (owner, 2026-11-18): planned in
  `build-connector-credentials`, not in this branch.**

## 7. What this review could not verify

- Azure Key Vault and CyberArk Conjur against real services (fakes and recorded shapes only).
- HashiCorp Kubernetes and AppRole login, and dynamic leases, against a real Vault (the real-vault tests use the static Token method
  and KV reads only).
- The full AgentRunner suite on this branch (not run by this review).
- Production deployment manifests (environment pinning, file mounts, per-host vault identities): none exist in the repository.
