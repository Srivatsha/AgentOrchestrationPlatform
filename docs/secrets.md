# Secrets: how the platform gets its keys and credentials

<!-- File: secrets.md. Operator guide for build-vault-secrets. Design and alternatives: docs/architecture/decisions/0003-vault-secrets.md.
     Local development steps (the optional vault container, scripts) are in docs/local-development.md. -->

Every key and secret the platform needs comes from a vault through one port, `IPlatformSecretProvider`. **Switching vault is configuration only: change `Secrets:Provider` and its section, no code.**

## Order of preference (enforced)

1. **Workload identity**, so no secret is stored: Kubernetes or Azure workload identity, managed identity, an S3 role (web identity, ECS task role, instance profile).
2. **A vault**, reached with that identity (or with a credential file mounted into the pod).
3. **User secrets**, only when the environment is `Development`.

Outside Development the host refuses to start if a secret comes from configuration or the environment instead (see "What production refuses").

## Choosing the provider

`Secrets:Provider` is one of `HashiCorp`, `AzureKeyVault`, `CyberArkConjur`, `Development`.
- Development with no `Secrets:Provider`: the seam is off and every legacy setting (user secrets, `appsettings`) works exactly as before.
- Any other environment: a provider is required.
- Common settings: `Secrets:RefreshInterval` (default `00:05:00`, minimum 10 seconds), `Secrets:MaxStaleness` (default `01:00:00`, not below the refresh interval), `Secrets:RequestTimeout` (default `00:00:10`, 1 to 120 seconds).

### HashiCorp Vault (KV v2), section `Secrets:HashiCorp`

| Setting | Meaning |
|---|---|
| `Address` | https URL (plain http only to a loopback host, for the dev container) |
| `Namespace` | optional Vault Enterprise namespace |
| `Mount` / `PathPrefix` | KV v2 mount (default `secret`) and prefix (default `agentplatform`); a logical name `artifacts/kek-ring` is read from `<Mount>/data/<PathPrefix>/artifacts/kek-ring` |
| `AuthMethod` | `Kubernetes` (needs `Role`, `JwtPath`, `KubernetesMount`), `AppRole` (needs `RoleId` and `SecretIdPath`, a mounted file), or `Token` (Development only, with `Token`) |
| `LeaseMount` | secrets engine for dynamic leases (default `database`), used by the Broker |

Each secret is one KV secret with the key `value`. A key ring is the JSON below in that key.

### Azure Key Vault, section `Secrets:AzureKeyVault`

| Setting | Meaning |
|---|---|
| `VaultName` or `VaultUri` | `https://<name>.vault.azure.net/`, or a full https URI |
| `PathPrefix` | optional prefix; names are flattened (`artifacts/kek-ring` becomes `<prefix>-artifacts-kek-ring`) |
| Identity | automatic: workload identity federation when `AZURE_FEDERATED_TOKEN_FILE`, `AZURE_CLIENT_ID` and `AZURE_TENANT_ID` are set; otherwise managed identity (`IDENTITY_ENDPOINT`, else IMDS). No client secret flow exists. |

### CyberArk Conjur, section `Secrets:CyberArkConjur`

| Setting | Meaning |
|---|---|
| `ApplianceUrl`, `Account` | https URL of Conjur and the account |
| `Authenticator` | `Jwt` (needs `ServiceId`, `HostId`, `JwtPath`), or `ApiKey` (Development only, with `ApiKey`) |
| `PathPrefix` | variable id prefix (default `agentplatform`) |

Conjur reads the version metadata before and after the value and labels the value with that version only when both agree. When metadata cannot be read (the host lacks `read` on the variable) the version label is `sha256-` plus the first 16 hex characters of the value's SHA-256, so a rotation still changes the label.

CyberArk is Conjur REST. The Central Credential Provider (CCP) is deferred (it returns only the current value and needs client certificates).

### Development, section `Secrets:Development`

Values under `Secrets:Development:<logical name>` (user secrets), for example `dotnet user-secrets set "Secrets:Development:artifacts/kek-ring" "<json>"`. Refuses to run outside Development.

### The Credential Broker

The Broker uses the same adapters on a separate path. Put overrides under `Secrets:Broker:<adapter>` (for example `Secrets:Broker:HashiCorp:PathPrefix=broker-credentials`, or its own `Role`). HashiCorp issues and revokes dynamic leases (`LeaseMount`) from the role `t<tenant id, 32 hex digits>_<target>_<scope>`; Azure and Conjur hold each credential as `credentials/<tenant id>/<target>/<scope>` (build-connector-credentials: every name carries the tenant, so two tenants never share a credential even with the same scope name). Target and scope are lower-cased and must each be one segment of letters, digits and inner hyphens, at most 40 characters; anything else is refused with no vault call. A credential stored under the old name `credentials/<target>/<scope>` is no longer read: move it to the tenant-bound name. The in-memory backend runs only in Development.

## Logical names

| Name | Holds | Used by |
|---|---|---|
| `artifacts/kek-ring` | key ring (JSON), two keys | Runner, Platform API (read) |
| `artifacts/s3-access-key`, `artifacts/s3-secret-key` | static S3 keys, only when there is no workload identity | Runner, Platform API |
| `llm/provider-kek-ring` | key ring (JSON), two keys | LLM Gateway hosts |
| `service-auth/runner-private-key` | PEM key set (JSON), two RSA 2048 or larger private keys (a single PEM still works) | Runner only |
| `service-auth/runner-public-key` | PEM key set (JSON), the two matching public keys (a single PEM still works) | Platform API (read at start from configuration, then followed live) |
| `auth/user-token-signing-key` | key ring (JSON), two keys (a single base64 key still works) | Platform API (read at start from configuration, then followed live) |
| `observability/otlp-headers` | OTLP auth headers | hosts with telemetry (overlaid) |
| `db/platform-connection`, `db/runner-connection`, `db/tenancy-connection`, `db/durable-task-connection`, `db/broker-connection` | full connection string when it carries a password (omit for integrated or workload identity) | each host |

Names are 1 to 4 `/`-separated segments of lower-case letters, digits and hyphens. Anything else is refused (no traversal).

### Key set format (rings and PEM sets)

Every rotatable key secret is a key set with TWO keys, a primary and a secondary (like Azure storage keys). The same JSON envelope serves the symmetric rings (artifact KEK, LLM KEK, user-token key: `keys` hold base64 of 32 bytes) and the Runner's PEM sets (`keys` hold PEM text):

```json
{"active":"2026-11-b","generation":3,"rotatedAt":"2026-11-18T10:00:00Z","retired":["2026-05-a"],
 "createdAt":{"2026-11-a":"2026-11-01T09:00:00Z","2026-11-b":"2026-11-18T10:00:00Z"},
 "keys":{"2026-11-a":"<base64 of 32 random bytes, or PEM>","2026-11-b":"<base64 of 32 random bytes, or PEM>"}}
```
- Required: `active` (an id present in `keys`) and `keys`. A ring key is exactly 32 non-zero bytes; ids are 1 to 100 letters, digits, `.`, `_`, `-`.
- Added fields, all optional and backward compatible (a missing one means unknown or zero): `generation` (a non-negative integer; missing = 0), `rotatedAt` (ISO 8601), `retired` (ids announced as retired), `createdAt` (ISO 8601 per id, for the age check).
- Backward compatibility: a plain base64 key (the user-token key before rings) or one plain PEM (the Runner keys before sets) still loads as a one-key set with id `legacy` and generation 0. It works, and is reported `RotationNeeded` / `SingleKeyOnly`. To migrate, write a set that keeps the old key under the id `legacy` (same material), adds the second key, and carries `generation` 1 or more.

#### What a host accepts on refresh

A host replaces the key set it uses only when the refreshed set follows the rotation rules; otherwise it **refuses** it, keeps the last good set, logs a warning (no key id, name or path) and reports `RefusedRefresh` in the secret-health status. The first set a host reads is always accepted. The rules:

| Rule | Reason reported when broken |
|---|---|
| `generation` must not go down | `GenerationRegressed` |
| A key id must not keep its name with different material | `KeyMaterialChanged` |
| A changed `active` needs a strictly higher `generation` | `UnannouncedActivation` |
| The new active id must already be listed in the previous set (add a key in one step, make it active in the next) | `UnlistedActivation` |
| The active id must not be in `retired` (the new list or the previous one) | `ActiveKeyRetired` |
| An id that was retired and is no longer held must not reappear in `keys` | `RetiredKeyReturned` |
| `generation` may rise by at most 1000 in one write and must stay below `2147482647` | `GenerationOutOfRange` |
| A dropped id needs a strictly higher `generation`, must be listed in `retired` (in the new set, or already in the previous one), and must not be the previous active id | `DroppedKeyInUse` |
| The text must be a valid set, and the host that reads it must be able to load every key (a PEM it cannot import, a private key in the public set, the wrong key type) | `InvalidRing` |

Fix a refused set by writing a new version that follows the rules; the status clears when a good version is read, or when the vault is back on the version the host already accepted (for example, the bad write was deleted).

## Rotating a key (no restart): the three-step procedure

Applies to `artifacts/kek-ring`, `llm/provider-kek-ring`, `auth/user-token-signing-key` and the Runner pair (`service-auth/runner-private-key` with `service-auth/runner-public-key`). With two keys, verification and decryption accept BOTH listed keys at every step, so nothing needs a restart and nothing is rejected during the change window. Each step is one new version of the secret(s); every step raises `generation` by one. Within `Secrets:RefreshInterval` every host swaps its set in place.

Let the set be `{primary (active), secondary}`.

1. **Regenerate the secondary.** Generate a new key (ring: `openssl rand -base64 32`; Runner: a new RSA 2048 pair). Write a version where the secondary is replaced by the new key under a NEW id, the old secondary id is listed in `retired`, `active` is still the primary, and `generation` is one higher. Nothing signs or encrypts with the new key yet; a token or ciphertext made with the removed secondary is no longer accepted.
2. **Switch signing or encryption to the new secondary.** Write a version with the same two keys, `active` set to the new secondary's id, `generation` one higher. New tokens and ciphertext use it; the old primary is still listed, so everything made before the switch is still accepted.
3. **After the change window, regenerate the old primary.** Wait until nothing made with the old primary is still needed: for the KEK rings, until the re-wrap maintenance commands (`--rewrap-artifact-keys`, the provider-key rotation endpoint) have re-encrypted old rows; for tokens, until the longest token lifetime has passed. Then write a version where the old primary is replaced by a new key under a new id, its old id is listed in `retired`, `active` is unchanged (it is the other key), `generation` is one higher. A key you drop is no longer accepted.

Afterwards the roles swap: the next rotation starts by regenerating the key that is now not active.

The Runner pair. The Runner's private set and the Platform API's public set are two secrets, so publish the PUBLIC set first and the private set second at every step (the Platform API must be able to verify what the Runner is about to sign with). The Runner signs with the active private key (its id becomes the token's `kid`); the Platform API accepts a service token signed by any listed public key and never holds a private one. Both sets use the same ids and the same generation numbers.

The Runner's own secrets are not shown by the Platform API's status route; check the Runner's log for the refusal warning there.

### Secret-health status

`GET /api/v1/admin/secret-health` (tenant Admin, user principals only; a service principal and every other persona get 403, no token 401) returns the status of the secrets the Platform API host holds:

```json
{"items":[{"name":"artifacts/kek-ring","state":"Ok","reason":"None"},
          {"name":"auth/user-token-signing-key","state":"RotationNeeded","reason":"SingleKeyOnly"}]}
```
- `name`: the logical secret name. `state`: `Ok`, `RotationNeeded` or `RefusedRefresh`. `reason`: `None`, `KeyTooOld`, `SingleKeyOnly`, `InvalidRing`, `GenerationRegressed`, `UnannouncedActivation`, `DroppedKeyInUse`, `KeyMaterialChanged`, `UnlistedActivation`, `ActiveKeyRetired`, `RetiredKeyReturned` or `GenerationOutOfRange`. Items are ordered by name. Nothing else is returned: no value, key id, version or path. The list is empty when no secrets provider is configured (Development).
- `RotationNeeded` when a key set holds only one key where two are expected (`SingleKeyOnly`), or when a key whose `createdAt` is recorded is older than `Secrets:Rotation:MaxAgeDays` (default 90; `KeyTooOld`). A key with no `createdAt` is of unknown age and is NOT flagged for age: record `createdAt` to get the age check. `RefusedRefresh` wins when both apply.
- Secrets that are not key sets (connection strings, OTLP headers, S3 keys) are listed as `Ok` once read; they are not age-checked.

Still restart-required (read once at start): connection strings (`db/*`), `observability/otlp-headers`, and the S3 static keys.

## Vault identities and policies

The application cannot tell the three hosts apart at the vault: they all read the same logical names with the same adapter. The separation that keeps a compromised Platform API from signing service tokens, and keeps the Broker away from platform secrets, exists only if the vault is set up this way. Do all of the following before production.

**One identity per host.** The Platform API, the Runner and the Credential Broker each authenticate as their own vault identity (a HashiCorp Kubernetes or AppRole role, an Azure managed or workload identity, a Conjur host). Never share an identity or a role between hosts.

| Identity | May read | Must not read |
|---|---|---|
| Platform API | `artifacts/*`, `llm/provider-kek-ring`, `service-auth/runner-public-key`, `auth/user-token-signing-key`, `observability/otlp-headers`, `db/platform-connection`, `db/tenancy-connection`, `db/durable-task-connection` | `service-auth/runner-private-key` (denied explicitly), the Broker prefix, the lease mount |
| Runner | `artifacts/*`, `llm/provider-kek-ring`, `service-auth/runner-private-key`, `observability/otlp-headers`, `db/runner-connection`, `db/durable-task-connection` | the Broker prefix, the lease mount |
| Credential Broker | only its own prefix (`credentials/*` under `Secrets:Broker:<provider>:PathPrefix`), `db/broker-connection` under the platform prefix, `observability/otlp-headers`, and (HashiCorp) the lease mount | every other platform secret, above all `service-auth/runner-private-key` |

**The Broker has its own prefix.** Set `Secrets:Broker:HashiCorp:PathPrefix` (or the Azure or Conjur equivalent) to a value different from the platform's `PathPrefix`. Outside Development the Broker host refuses to start when its effective prefix equals the platform prefix.

**HashiCorp policy (KV v2, mount `secret`, prefix `agentplatform`).** Platform API:

```hcl
path "secret/data/agentplatform/artifacts/*"                     { capabilities = ["read"] }
path "secret/data/agentplatform/llm/*"                           { capabilities = ["read"] }
path "secret/data/agentplatform/service-auth/runner-public-key"  { capabilities = ["read"] }
path "secret/data/agentplatform/auth/*"                          { capabilities = ["read"] }
path "secret/data/agentplatform/observability/*"                 { capabilities = ["read"] }
path "secret/data/agentplatform/db/*"                            { capabilities = ["read"] }
path "secret/metadata/agentplatform/*"                           { capabilities = ["read"] }
path "secret/data/agentplatform/service-auth/runner-private-key" { capabilities = ["deny"] }
```

Runner: the same, except that `service-auth/runner-public-key` and `auth/*` are not needed and `service-auth/runner-private-key` is `read`. Credential Broker (prefix `broker-credentials`, lease mount `database`):

```hcl
path "secret/data/broker-credentials/*"                    { capabilities = ["read"] }
path "secret/metadata/broker-credentials/*"                { capabilities = ["read"] }
path "secret/data/agentplatform/db/broker-connection"      { capabilities = ["read"] }
path "secret/data/agentplatform/observability/*"           { capabilities = ["read"] }
path "database/creds/*"                                    { capabilities = ["update"] }
path "sys/leases/revoke/database/creds/*"                  { capabilities = ["update"] }
```

The Broker revokes with `PUT v1/sys/leases/revoke/<LeaseMount>/creds/<role>/<id>` and only for a lease id under its own role path, so the last rule is all it needs. Do not grant `sys/leases/revoke` (the body form) or `sys/leases/revoke-prefix`. Set each lease role's `default_ttl` and `max_ttl` no higher than the Broker's maximum TTL.

**Azure Key Vault.** Assign the built-in `Key Vault Secrets User` role to each host identity scoped to the individual secret (resource id `.../vaults/<vault>/secrets/<flattened name>`), not to the vault, or use one vault per host. The Platform API identity has no assignment on the `service-auth-runner-private-key` secret. Broker secrets use their own `PathPrefix`, and the Broker identity is assigned only on those. The token `Authority` must be https outside Development.

**CyberArk Conjur.** Give each host its own Conjur host identity and permit `read` and `execute` only on the variables it needs (`read` is required for version metadata; without it the adapter labels versions by a hash of the value):

```yaml
- !permit
  role: !host agentplatform/platform-api
  privileges: [read, execute]
  resources:
    - !variable agentplatform/artifacts/kek-ring
    - !variable agentplatform/service-auth/runner-public-key
- !permit
  role: !host agentplatform/runner
  privileges: [read, execute]
  resources:
    - !variable agentplatform/artifacts/kek-ring
    - !variable agentplatform/service-auth/runner-private-key
- !permit
  role: !host agentplatform/broker
  privileges: [read, execute]
  resources:
    - !variable broker-credentials/credentials/salesforce/read-only
```

The Platform API host has no permit on `agentplatform/service-auth/runner-private-key`.

## What production refuses

Outside the Development environment a host refuses to start (the message names setting keys only, never values) when:
- **(a)** `Secrets:Provider` is unset or `Development`.
- **(b)** any of these is non-empty in `IConfiguration`, from any source (files, environment, user secrets): `Artifacts:Encryption:KeyEncryptionKeys:*`, `Artifacts:S3:AccessKeyId`, `Artifacts:S3:SecretAccessKey`, `LlmGateway:ProviderKeys:KeyEncryptionKey`, `LlmGateway:ProviderKeys:KeyEncryptionKeys:*`, `LlmGateway:Vault:Token`, `ServiceAuth:PrivateKeyPem`, `Jwt:SigningKeyBase64`, `Observability:Otlp:Headers`, `Secrets:HashiCorp:Token`, `Secrets:CyberArkConjur:ApiKey`, `Secrets:Development:*`, or a `ConnectionStrings:*` value containing `Password=` or `Pwd=`.
- **(c)** any other non-empty setting (a key containing `:`) whose last name segment ends in `Secret`, `Password`, `Pwd`, `PrivateKey`, `PrivateKeyPem`, `Token`, `ApiKey`, `AccountKey`, `SigningKey`, `SecretKey`, `Passphrase` or `Credentials`, unless it is on the allowlist (`ProductionSecretGuard.NonSecretNames`). For a numbered array entry such as `Keycloak:ClientSecrets:0` the parent name is checked too. File path settings such as `PrivateKeyPath`, `SecretIdPath`, `JwtPath` and `TokenPath` never match.
- **(d)** any setting whose name ends `ConnectionString` (for example `DurableTask:ConnectionString`) with `Password=` or `Pwd=` in it, and any non-empty value that contains a PEM private key block (`PRIVATE KEY-----`).

Values the host itself read from the vault at start (connection strings, the signing key, the Runner public key, OTLP headers) are not flagged; the same setting from another source is.

Related rules: the Runner never generates a service key outside Development; a static HashiCorp token, a Conjur API key and the Development adapter are refused outside Development; the in-memory Broker backend runs only in Development; every vault address must be https (loopback http only for a dev container); there is no option to skip TLS validation.

## Required secrets by host

With a provider configured, a host reads these at start and does not start if one is missing or invalid: any host that registers the artifact store with a backend needs `artifacts/kek-ring`; any host that composes the LLM Gateway (the Platform API, the Runner) needs `llm/provider-kek-ring`; the Runner needs `service-auth/runner-private-key` when it first signs. Everything else (connection strings, the user-token signing key, the Runner public key set, OTLP headers, S3 keys) is optional: when the vault holds none, the host keeps its integrated, file or workload identity setting.

## When the vault is down

Hosts keep serving the last good value for up to `Secrets:MaxStaleness`, logging a warning with no secret names or values, then calls fail. A host that cannot read a required secret at start does not start.

## Logging and telemetry

No secret value, key id, vault path or logical name is logged, put in a span attribute or a metric label. `SecretValue` and `SecretKeyRing` print as `[redacted ...]`, and `SecretName.ToString()` returns the fixed text `[secret-name]` (read `Value` deliberately when the name is needed).

Adapters never follow an HTTP redirect (a 3xx from a vault is an error, so the vault token is never sent to another host), and refuse a response body over 1 MiB.
