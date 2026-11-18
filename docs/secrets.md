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

The Broker uses the same adapters on a separate path. Put overrides under `Secrets:Broker:<adapter>` (for example `Secrets:Broker:HashiCorp:PathPrefix=broker-credentials`, or its own `Role`). HashiCorp issues and revokes dynamic leases (`LeaseMount`); Azure and Conjur hold each credential as `credentials/<target>/<scope>`. The in-memory backend runs only in Development.

## Logical names

| Name | Holds | Used by |
|---|---|---|
| `artifacts/kek-ring` | key ring (JSON) | Runner, Platform API (read) |
| `artifacts/s3-access-key`, `artifacts/s3-secret-key` | static S3 keys, only when there is no workload identity | Runner, Platform API |
| `llm/provider-kek-ring` | key ring (JSON) | LLM Gateway hosts |
| `service-auth/runner-private-key` | PEM, RSA 2048 or more | Runner only |
| `service-auth/runner-public-key` | PEM | Platform API (overlaid as `ServiceAuth:PublicKeyPem`) |
| `auth/user-token-signing-key` | base64 key | Platform API (overlaid as `Jwt:SigningKeyBase64`) |
| `observability/otlp-headers` | OTLP auth headers | hosts with telemetry (overlaid) |
| `db/platform-connection`, `db/runner-connection`, `db/tenancy-connection`, `db/durable-task-connection`, `db/broker-connection` | full connection string when it carries a password (omit for integrated or workload identity) | each host |

Names are 1 to 4 `/`-separated segments of lower-case letters, digits and hyphens. Anything else is refused (no traversal).

### Key ring format

```json
{"active":"2026-11","keys":{"2026-05":"<base64 of 32 random bytes>","2026-11":"<base64 of 32 random bytes>"}}
```
Every key is exactly 32 non-zero bytes, ids are 1 to 100 letters, digits, `.`, `_`, `-`, and the active id must be present.

## Rotating a key ring (no restart)

1. Generate a new 32 byte key (`openssl rand -base64 32`).
2. Write a new version of the ring secret: all existing ids kept, the new id added, `active` set to the new id.
3. Within `Secrets:RefreshInterval` every host swaps its ring in place. New writes use the new id; old ciphertext still decrypts.
4. Re-wrap or re-encrypt old rows with the existing maintenance commands (`--rewrap-artifact-keys`, the provider-key rotation endpoint). Only then drop the old id from the ring, in a later version.

Rotating `service-auth/runner-private-key`: the Runner signs with the new key from its next mint; publish the matching `runner-public-key` first (the Platform API reads it at start, so restart it, or run both keys during the change window).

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

With a provider configured, a host reads these at start and does not start if one is missing or invalid: any host that registers the artifact store with a backend needs `artifacts/kek-ring`; any host that composes the LLM Gateway (the Platform API, the Runner) needs `llm/provider-kek-ring`; the Runner needs `service-auth/runner-private-key` when it first signs. Everything else (connection strings, the signing key, the Runner public key, OTLP headers, S3 keys) is optional: when the vault holds none, the host keeps its integrated, file or workload identity setting.

## When the vault is down

Hosts keep serving the last good value for up to `Secrets:MaxStaleness`, logging a warning with no secret names or values, then calls fail. A host that cannot read a required secret at start does not start.

## Logging and telemetry

No secret value, key id, vault path or logical name is logged, put in a span attribute or a metric label. `SecretValue` and `SecretKeyRing` print as `[redacted ...]`, and `SecretName.ToString()` returns the fixed text `[secret-name]` (read `Value` deliberately when the name is needed).

Adapters never follow an HTTP redirect (a 3xx from a vault is an error, so the vault token is never sent to another host), and refuse a response body over 1 MiB.
