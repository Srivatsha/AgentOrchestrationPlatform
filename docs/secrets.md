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

## What production refuses

Outside the Development environment a host refuses to start (the message names setting keys only, never values) when:
- **(a)** `Secrets:Provider` is unset or `Development`.
- **(b)** any of these is non-empty in `IConfiguration`, from any source (files, environment, user secrets): `Artifacts:Encryption:KeyEncryptionKeys:*`, `Artifacts:S3:AccessKeyId`, `Artifacts:S3:SecretAccessKey`, `LlmGateway:ProviderKeys:KeyEncryptionKey`, `LlmGateway:ProviderKeys:KeyEncryptionKeys:*`, `LlmGateway:Vault:Token`, `ServiceAuth:PrivateKeyPem`, `Jwt:SigningKeyBase64`, `Observability:Otlp:Headers`, `Secrets:HashiCorp:Token`, `Secrets:CyberArkConjur:ApiKey`, `Secrets:Development:*`, or a `ConnectionStrings:*` value containing `Password=` or `Pwd=`.
- **(c)** any other non-empty setting (a key containing `:`) whose last name segment ends in `Secret`, `Password`, `Pwd`, `PrivateKey`, `PrivateKeyPem`, `Token` or `ApiKey`, unless it is on the allowlist (`ProductionSecretGuard.NonSecretNames`). File path settings such as `PrivateKeyPath`, `SecretIdPath`, `JwtPath` and `TokenPath` never match.

Values the host itself read from the vault at start (connection strings, the signing key, the Runner public key, OTLP headers) are not flagged; the same setting from another source is.

Related rules: the Runner never generates a service key outside Development; a static HashiCorp token, a Conjur API key and the Development adapter are refused outside Development; the in-memory Broker backend runs only in Development; every vault address must be https (loopback http only for a dev container); there is no option to skip TLS validation.

## Required secrets by host

With a provider configured, a host reads these at start and does not start if one is missing or invalid: any host that registers the artifact store with a backend needs `artifacts/kek-ring`; any host that composes the LLM Gateway (the Platform API, the Runner) needs `llm/provider-kek-ring`; the Runner needs `service-auth/runner-private-key` when it first signs. Everything else (connection strings, the signing key, the Runner public key, OTLP headers, S3 keys) is optional: when the vault holds none, the host keeps its integrated, file or workload identity setting.

## When the vault is down

Hosts keep serving the last good value for up to `Secrets:MaxStaleness`, logging a warning with no secret names or values, then calls fail. A host that cannot read a required secret at start does not start.

## Logging and telemetry

No secret value, key id, vault path or logical name is logged, put in a span attribute or a metric label. `SecretValue` and `SecretKeyRing` print as `[redacted ...]`.
