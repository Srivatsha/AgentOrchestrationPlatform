# Secrets: how the platform gets its keys and credentials

<!-- File: secrets.md. Operator guide for build-vault-secrets. Design and alternatives: docs/architecture/decisions/0003-vault-secrets.md.
     Local development steps (the optional vault container, scripts) are in docs/local-development.md. -->

Every key and secret the platform needs comes from a vault through one port, `IPlatformSecretProvider`. **Switching vault is configuration only: change `Secrets:Provider` and its section, no code.**

## Order of preference (enforced)

1. **Workload identity**, so no secret is stored: Kubernetes or Azure workload identity, managed identity, an S3 role (web identity, ECS task role, instance profile).
2. **A vault**, reached with that identity (or with a credential file mounted into the pod).
3. **User secrets**, only when the environment is `Development`.

Outside Development the host refuses to start if a secret comes from configuration or the environment instead (see "What production refuses").

## Not yet merged (feat/destination-simplification), 2026-11-20: credentials bound to the approved destination

Owner decision: the product enforces no host lists; network egress is the enterprise network's job. What the lists protected, a credential reaching a host nobody approved, is kept by **binding**:
- **The rule.** The Credential Broker issues a credential only for the destination of the connection revision it belongs to (relational server and port, mailbox server and port, or base URL host and port), taken from the revision row, never from the request. An **Active** revision (approved by a second person) gets it for its own destination. A **Draft** gets it only after it is submitted for approval (an open submission), only for its own destination, and only while no Active revision of the tenant binds the same scope to a different destination (D1). Changing a destination makes a new revision that needs approval again. A scope shared by several connections reaches each approved connection's own destination only.
- **Run leases without a connection (D2).** Refused for Relational, mailbox and browser secure text, and for any scope a connection revision of the tenant references; a plain Credential asset scope that no connection uses keeps today's behaviour.
- **The Runner** still checks the actual socket destination before it sends a credential (`CredentialBoundHost`, `BoundServer`, `LOGIN_HOST_MISMATCH`); only the source of the allowed destination changed, from a list to the revision.
- **Fixed protections, in code, no setting and no off switch:** never the platform's own endpoints (the S1 database fingerprint; the Platform API, Broker and platform databases for HTTP and the browser); never cloud metadata or link-local addresses; loopback only when the host environment is exactly Development (IHostEnvironment, D3); private and intranet addresses allowed; IP shorthand and IDNA normalisation, DNS-rebind checks at connect time, no cross-host redirects, read-only logins, redaction and audit stay.
- **Retired:** `security.CredentialScopeAllowedHosts` and `CredentialScopeHostBindings` (migration 0053) are no longer read and stay in place, deprecated; the `/api/v1/credential-scopes/.../allowed-hosts` routes, the Console screen and the `credentials.hosts.manage` permission (migration 0061) are gone; `RelationalEngine:AllowedServers`/`AllowedPorts`, `EmailIntake:AllowedServers`/`AllowedPorts`, `AgentToolkit:AllowedHosts` and `Connectors:AllowedPorts` are ignored (logged once by name when present).
- **Audit:** every delivery and refusal is still audited through `IAuditWriter` (`broker.lease.*`, `broker.probe.*`, `runner.connector.secret-delivered`, `runner.database.login-delivered`, `runner.mailbox.credential-delivered`); the host-policy attribute now reads `Bound` or the refusal code (`NotSubmitted`, `DestinationMismatch`, `ScopeBoundElsewhere`, `ConnectionRequired`, `RevisionNotUsable`, `Unavailable`). Old records keep `Listed`, `NoListLegacyAllow` and `HostNotListed`.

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

Values under `Secrets:Development:<logical name>` (user secrets), for example `dotnet user-secrets set "Secrets:Development:artifacts/kek-ring" "<json>"`. Refuses to run outside Development. When `Secrets:Development:CredentialsFile` names a file (the Credential Broker only, SE-L04: the Platform API is never given it), a `credentials/...` name is looked up in that file first (build-browser-connection-wizard; see "Logins by name"), then here.

### The Credential Broker

The Broker uses the same adapters on a separate path. Put overrides under `Secrets:Broker:<adapter>` (for example `Secrets:Broker:HashiCorp:PathPrefix=broker-credentials`, or its own `Role`). HashiCorp issues and revokes dynamic leases (`LeaseMount`) from the role `t<tenant id, 32 hex digits>_<target>_<scope>`; Azure and Conjur hold each credential as `credentials/<tenant id>/<target>/<scope>` (build-connector-credentials: every name carries the tenant, so two tenants never share a credential even with the same scope name; see "Connector credentials (Broker)" below). Target and scope are lower-cased and must each be one segment of letters, digits and inner hyphens, at most 40 characters; anything else is refused with no vault call. A credential stored under the old name `credentials/<target>/<scope>` is no longer read: move it to the tenant-bound name. The in-memory backend runs only in Development.

## Connector credentials (Broker)

Status: since `03c9da80`. Design record: ADR 0001 addendum and `docs/architecture/threat-model-connector-credentials.md` (ids CC-nn and CC-Fnn below). Every security-relevant event on these paths is a row in `audit.AuditEvents`: see `docs/audit.md`.

### How a connector call gets its secret

A connector (today the HttpApi `request` operation) never holds a credential in its definition, tool, connection or run input. The path at call time is:

1. The Runner is about to send a credentialed connector call (or a connection test, see "Probe lease"). It mints a short-lived **Broker service token** for the tenant of the run and calls the Broker (`POST /credentials`).
2. The Broker checks the caller (below), checks that the run is Running, belongs to the token's tenant and declared the scope, applies the quota and TTL clamp, then asks the vault for the secret.
3. The Broker writes the lease record and the audit row **before** it answers (no record or no audit row means nothing is issued and the backend lease is revoked), then returns the secret once in the response.
4. The Runner places it on the wire (see "Placements"), scrubs the response, and revokes the lease (`POST /credentials/revoke`) at step end on every path, success, failure or cancel. A revoke failure never fails the step.

The secret is never stored by the Broker (no column holds it), never logged, never put in a span, audit row, step output or artifact (CC-31..CC-33, tests `NoSecretEntersAnyAuditRowOrLog`, `AnEchoedSecret_LeavesNoTraceAnywhere`). Every Broker response is `Cache-Control: no-store`.

**Names are tenant-bound.** For a dynamic vault (HashiCorp) the lease comes from the role `t<tenant id, 32 hex digits>_<target>_<scope>`. For a static vault (Azure, Conjur, and the Development store) the secret is `credentials/<tenant id>/<target>/<scope>`. Target and scope each are one segment (see "Scope name rule"), so the name cannot be forged by a crafted scope and two tenants never share a credential even with the same scope name (CC-14, CC-15). The tenant is the token's `tenant_id`, compared with the run's tenant first; a request body never supplies it.

### App-to-app authentication (Runner to Broker)

Every Broker route needs a **signed service assertion** (an RS256 or ES256 JWT) from the Runner; there is no anonymous route, and a fallback policy denies anything undeclared (an unknown route answers 401).

| Check | Rule |
|---|---|
| Algorithm and key | RS256 or ES256 only, signature required; the Broker holds only the Runner **public** key set (primary and secondary, rotation rules above). Private or symmetric key material in the Broker's settings stops the host. |
| Audience | `agentplatform-credential-broker` (`ServiceAuth:Audience`). The Broker refuses to start configured with the Platform API audience (`ServiceAuth:PlatformApiAudience`, default `agentplatform-platform-api-internal`), so a token for one service is no good at the other. |
| Lifetime | Expiry required, 30 s clock skew, not-before to expiry at most 300 s. The Runner mints per request with a 2 minute lifetime. |
| Principal | `token_use=service`, `sub` equal to `client_id`; `client_id` must be an ACTIVE `tenancy.ServiceAccounts` row. A user token is refused (401). |
| Permission | `svc.credentials.lease` for `POST /credentials`, `svc.credentials.revoke` for `POST /credentials/revoke`, `svc.credentials.probe` for `POST /credentials/probe`. Only the `agent-runner` account holds them (migrations 0049, 0051). A valid token without the permission is 403. |
| `host` claim | The Runner adds the machine name it asserts. It is recorded as `CallerHostReported` only; it is **never trusted** and never used for a decision. |

Failures are audited (`broker.auth.failed`, coalesced) and a source that fails authentication too often gets 429. The `jti` is recorded but there is no replay cache: a captured token is replayable until it expires (at most 5 minutes) for its own tenant (CC-F14, deferred), which is one more reason the transport guard below matters.

### The lease table, the reaper and revoke

`security.CredentialLeases` (migration 0049, extended by 0051) holds one row per issued credential: lease id, run id (or connection test id for a probe lease: exactly one of the two), tenant, target type, scope name, the vault's backend lease id, the client it was issued to, issued, expiry and revoked times, and the reaper back-off columns. **No column holds the credential.** After insert only `RevokedAt`, `ReapAttempts` and `NextReapAt` may change (`DENY UPDATE` on the rest, `DENY DELETE`, both for `app_role`).

* **Revoke** takes only the lease id. Scope, backend lease id, tenant and owner client come from the row; a foreign tenant or client, or an unknown id, gets the same 404. Revoking twice is harmless.
* **Reaper.** A hosted service sweeps every `CredentialBrokerPolicy:ReaperInterval` (default 1 minute; zero or less turns it off) and revokes up to `ReaperBatchSize` (default 100) unrevoked rows past `ExpiresAt`, oldest first. A row whose revoke keeps failing backs off exponentially, so failing rows cannot starve newer ones. A lease past its TTL is therefore revoked even if the Runner crashed. TTL is the Broker's default 15 minutes, clamped to `MaxTtl` (1 hour); the vault role's own `default_ttl` and `max_ttl` must not exceed `MaxTtl` (an operator rule, not checked in code: CC-F07).

### Probe lease (credentialed Test connection)

A connection test has no run, so it cannot use the run-bound lease. `POST /credentials/probe` (`svc.credentials.probe`) takes exactly one id: a connection test id, or (build-connection-wizard part B) a relational job id. Target and scope come from the claimed test's revision, never from the request. It is granted only when the test exists, is claimed and running, belongs to the token's tenant, and the binding rule allows it: the destination (read by the Broker from the revision row, never from the request) is the revision's own, and the revision is **Active**, or a **Draft** with an open submission while no Active revision of the tenant binds the same scope to a different destination (D1; not yet merged, feat/destination-simplification, 2026-11-20, superseding the allowed-hosts lists of CC-F02, W8 and W31). Otherwise the test runs **without** a credential. Every other case (unknown, foreign, unclaimed, finished, no scope) is one denial and one HTTP answer. Limits: the lease lives 60 seconds (`ProbeMaxTtl`), one unrevoked probe lease per test, 60 per tenant per hour (`ProbeMaxPerTenantPerHour`), and probe leases also count towards the tenant's hourly lease quota. Test results show only generic outcomes (OK, `HTTP_STATUS <code>`, and the like).

### Relational (SQL Server) database logins

A SQL Server connection's login is a `Relational` credential scope (target type `Relational`, placement `database-login`). The vault secret MUST be exactly `{ "username": "...", "password": "..." }` (HashiCorp role `t<tenant>_relational_<scope>`, static name `credentials/<tenant>/relational/<scope>`); the Runner refuses any other shape (a `value` or `connectionString` field, an extra or missing field) and revokes the lease. A run call takes one lease per call (TTL at most 90 s, revoked when the call ends); a connection Test or Discover job takes the run-less probe lease of the job (`POST /credentials/probe` with `relationalJobId`, TTL 60 s). The login goes only to the server and port of the connection revision it belongs to (the binding rule; not yet merged, feat/destination-simplification, 2026-11-20, replacing the scope's allowed-hosts list and `RelationalEngine:AllowedServers`/`AllowedPorts`): an Active revision's approved server, or a submitted Draft's own server for Test and Discover; a run lease that names no connection is refused for every Relational scope (D2). The Runner decides the host itself for every purpose, from its own read of the revision, before it asks the Broker; the Broker decides again on its own read and returns the normalised server and port it approved (`approvedServer`, `approvedPort`), and the Runner refuses `LOGIN_HOST_MISMATCH` (lease revoked, no login handed out) when that differs from the server it is about to dial (WB-F01). The details of a Draft cannot be rewritten while a Test or Discover is open on it (409 `JOB_OPEN`; trigger `TR_RelationalConnectionDetails_NoChangeWhileJobOpen` is the database backstop).

**Operator note for dynamic secrets (HashiCorp database engine):** each lease is a database login. The role's revocation statements MUST end the login's sessions (for example `KILL` the sessions of the login, then drop it); a role that only drops the login leaves a connected session running until it ends. The engine opens one connection per call with pooling off and disposes it before the lease is revoked, so a correct revocation never has a live engine session to kill. Static (KV) logins rotate by changing the vault value: the next lease gets the new password.

### Placements (where the secret goes on the wire)

A connector manifest states only the placement; the secret fields come from the vault secret (a JSON object, or plain text, which arrives as `{"value": text}`).

| Manifest auth | Secret fields read | HttpApi engine |
|---|---|---|
| `apiKey`, placement `header` (named header) | `apiKey` (or `value`) | Sets that header to the value, replacing a same-named one |
| `apiKey`, placement `query` (named parameter) | `apiKey` (or `value`) | Adds the query parameter at send time and drops a same-named one; the logged and paged URL never carries it |
| `basic` | `username`, `password` | `Authorization: Basic base64(username:password)` |
| `bearer` | `token` (or `value`) | `Authorization: Bearer <token>` |
| `databaseLogin` (placement `database-login`) | `username`, `password` | **Refused** by the HTTP engine (`PLACEMENT_NOT_SUPPORTED`); a future relational engine reads these two fields |
| `oauth2ClientCredentials` | none defined | Refused (`PLACEMENT_NOT_SUPPORTED`) |
| `none` | none | No credential is delivered |

The engine follows no redirects, uses no proxy, and scrubs every exact leased value (and its JSON, backslash and URL escapes, and the Basic header's base64) of **6 or more characters** from records and error text; shorter values are not scrubbed, and a transformed echo is not caught. A model argument or fixed parameter cannot override the credential: a fixed parameter on the credential's own name is refused at tool definition and at run time (rule N1).

### Scope name rule

One rule everywhere (connection revisions, tool versions, workflow promotion and the Broker): a scope name is ASCII letters, digits and inner hyphens, 1 to 40 characters, no `_`, `.`, `/` or leading and trailing hyphen. It is lower-cased after the check. The same rule applies to the target type. A scope must also be **allowed** and declared by the workflow version the run executes.

**Owner decision, 2026-11-25 (supersedes C23, "operator curated, no API adds one"): "scope allowed" is the platform list OR the caller's own tenant row.** The platform list is `registry.AllowedCredentialScopes` (operator curated; `HttpApi/invoke` ships in migration 0029). A tenant row is `security.TenantCredentialScopes` (migration 0065), written only when a user with `connectors.manage` adds a login from the Console (see "Logins by name" below). It is decided in one place per path, always with the tenant from the validated token: `IConnectionStore.IsScopeAllowedAsync(tenantId, ...)` for connection save, activation and approval; `SqlCredentialScopeCatalog` for the picker (it lists both, the caller's tenant rows only); `PromotionReadiness` for promotion (the platform list plus the rows of the workflow's tenant). **Another tenant's row never counts.** The table accepts only the target types Browser, Relational and Mailbox, the Broker's segment rule is a database CHECK, rows cannot be deleted or re-keyed by the application role, and the Runner and Broker role cannot write it. A login can never squat a platform-list scope: a name already on the platform list is skipped when a scope is derived.

### TLS guards, and mutual TLS

* The Runner and the Agent Runtime refuse to start outside Development and Test when `CredentialBrokerBaseAddress` is not https, unless its host is loopback.
* The Broker refuses to start outside Development and Test when it is configured to listen on plain http on a non-loopback address (including the port-only `http_ports` settings, which bind every interface).
* Connector targets: plain `http` to a target is honoured only in Development and Test.

The Broker address guard is the floor the code enforces (https, or loopback http behind a TLS-terminating proxy or sidecar on the same host). Mutual TLS or a service mesh between Runner and Broker is deployment configuration and is recommended in any real network.

### Key placement: the Broker needs the Runner public key

The Broker verifies the Runner's tokens with the Runner **public** key. With a vault it reads `service-auth/runner-public-key` under **its own** vault prefix (`Secrets:Broker:<provider>:PathPrefix`, for example `broker-credentials`), not the platform prefix, and follows rotation live under the same rules as the Platform API. Without a vault in Development, set `ServiceAuth:PublicKeyPath` (`scripts/dev-services-up.ps1` passes the Runner's generated `public.pem`) or `ServiceAuth:PublicKeyPem`. The Broker never receives the private key (the identity table above).

### Static vaults are standing secrets

For Azure Key Vault and Conjur the "lease" is a standing secret: the Broker's expiry and revoke are bookkeeping only, and the value the Runner received stays valid until the owner rotates it in the vault. Least privilege in time exists only with a dynamic backend (a HashiCorp role that creates a short-lived login). Rotate static connector credentials on a schedule (CC-F06, deferred). An orphaned vault lease (a crash between issue and record, CC-F07) ends only with the vault's own TTL.

### Dev helper

In Development the Broker's dev credentials come from the git-ignored `scripts/.logs/dev-logins.json`, which `scripts/dev-services-up.ps1` loads into the Broker's own process environment as `Secrets__Development__credentials/<tenant>/<kind>/<scope>` (format in `docs/local-development.md`). Nothing is committed and nothing stays in your shell. A credential left at the old name `credentials/<target>/<scope>` is not found. Since revision 3 of project connections the Platform API no longer writes it: a developer adds a login with `scripts/dev-add-vault-login.ps1` (next section); the Broker re-reads the file when it changes.

### Which vault entry a run reads, with project links (not yet merged: branch feat/project-connections)
A run that calls a connection reads **the link's login**, not the connection's own: the Credential Broker selects the live link of (tenant, connection, the run's project), takes its Approved revision's frozen pair (target type and scope name of the link's Credential asset), and reads `credentials/<tenant>/<target>/<scope>` (or the HashiCorp role) for THAT pair. The pair the run requested (the declaration, the connection's Active pair) still decides the permission and the destination; it only no longer decides whose vault entry fills the login. A carried-over link names the connection's own pair, so today's calls read exactly today's entry. Two projects linked to one connection with two logins read two different entries. The Broker re-checks the pair's provenance at issue time (SE-P01), refuses a pair the connection replaced (SE-P07), and the Platform API still never reads a vault value back (no username on any view). The pair is a pointer in the database, never a secret; the audit records the issued scope name and the link, never a vault path.

### Logins by name: vault only (revision 3 of branch feat/project-connections, not yet merged), owner 2026-11-26

**The platform never takes, stores or writes a login.** The Console and the Platform API have no username or password field and no vault writer. A person with vault access (the vault team) stores the login in the vault; the platform creates only a pointer and checks, through the Credential Broker, that the pointer's entry exists.

- **Create** (`POST /api/v1/credential-logins`, body `{ connectionId, loginName, kind, projectId? }`; the wizard's Sign-in step, before the connection exists, sends `connectionType` and `connectionName` instead): creates the scope row in `security.TenantCredentialScopes` (the pair is Taken from then on, `CreatedAsLoginAt`, SE-R07) and the Credential asset with its **kind**, and answers `{ assetId, loginName, targetType, scopeName, kind, vaultEntryName, fields }`. Any value in the body (`username`, `password`, `secret`, `apiKey`, `token`, `clientSecret`, `value`, ...) is `400 LOGIN_VALUES_NOT_ACCEPTED` ("Logins are stored in your vault by your vault team; the platform never takes the values."). The platform derives the target type from the connection type (`browser` to Browser, `sql-server` to Relational, `mailbox` to Mailbox) and the scope from the connection name (a project login: from `<project name> <connection name>`; lower-case, runs of anything outside `a-z0-9` become one hyphen, at most 40 characters, `-2` to `-99` on a collision); the client never sends any part of either or of the entry name.
- **Replace is retired:** `PUT /api/v1/credential-logins/{assetId}` answers `410 LOGIN_REPLACE_RETIRED` ("Change the login in your vault; the platform reads it from there at run time."). Rotating a login is a change in the vault; the Broker reads the new value at the next lease.
- `CredentialLogins:Store` and `CredentialLogins:Development:File` are **obsolete and ignored** (a stale value in an old settings file does nothing). `ICredentialSecretWriter`, the Platform API's Development file writer composition and the "write-only vault policy" this section used to describe are **gone**: the Platform API holds **no vault right on `credentials/*`**, not even metadata.

**What the vault team stores (the `fields`).** The names the platform's real readers expect, by kind:

| Kind | Secret fields | Read by |
|---|---|---|
| `UsernamePassword` (SQL, website and IMAP mailbox logins) | `username`, `password` | the relational login source, the browser secure text, the IMAP client |
| `Microsoft365App` (a Graph mailbox) | `tenantId`, `clientId`, `clientSecret` | the Graph mailbox client |
| `ApiCredential` (HTTP) | `apiKey` (a bearer connection reads `token`, a basic one `username` and `password`: the connection's authentication placement decides) | the HTTP definition engine |

**The logical name and where each backend keeps it (SE-R06).** The platform shows only the LOGICAL name: `credentials/<tenant id (lower-case GUID)>/<target type>/<scope name>` (target and scope lower-cased; one pure function, `CredentialSecretNaming`, shared by the Broker, the Platform API and the Runner). It never shows an adapter's mount, `PathPrefix` or flattened name; this table is the only place the physical mapping is written:

| Backend | Where the entry lives |
|---|---|
| HashiCorp, dynamic (database secrets engine; what the Broker uses today) | a **role** named `t<tenant id, 32 hex digits>_<target>_<scope>` at `<LeaseMount>/roles/<role>`; the lease is issued at `<LeaseMount>/creds/<role>`. The name shown is the role name. |
| HashiCorp, static KV v2 (only if the Broker's backend is static) | `<mount>/data/<Broker PathPrefix>/credentials/<tenant>/<target>/<scope>`, the value in the key `value` as the JSON object text of the fields |
| Azure Key Vault | the secret `<PathPrefix>-credentials-<tenant>-<target>-<scope>` (Key Vault names have no hierarchy: `/` becomes `-`), the value the JSON object text of the fields |
| CyberArk Conjur | the variable `<PathPrefix>/credentials/<tenant>/<target>/<scope>` in the configured account, the value the JSON object text of the fields |
| Development | the row in `scripts/.logs/dev-logins.json` (or the key `Secrets:Development:credentials/<tenant>/<target>/<scope>`) |

*Azure caveat (pre-existing, recorded in the threat note):* `SecretName.Flattened` maps `/` to `-`, so two names can collide within one tenant if a target type contains a hyphen. The three login target types contain none, so today it cannot happen.

**`CredentialLogins:VaultEntryForm` (SE-R01).** A non-secret setting, `Static` (default) or `DynamicRole`, read by the **Platform API and the Runner** to choose which name they show. It **must match the Credential Broker's backend**: a dynamic backend (HashiCorp today) reads a role, every static backend reads `credentials/...`. `scripts/dev-services-up.ps1` sets `DynamicRole` with `-Vault` and leaves `Static` otherwise. The Broker logs a warning at start (no names) when its backend is dynamic, as a reminder. Any other value stops the host. The existence check and the `LOGIN_NOT_IN_VAULT` decision follow the branch the Broker's backend really takes (one shared decision in `StoreBackedSecretBackend`), so what is checked is always what a run would read. **Owner decision still open:** whether HashiCorp should serve Browser and Mailbox logins from KV (static) too; a database secrets engine cannot produce them today.

**"Is it in the vault?" (R3-B3, R3-B4).** The Platform API never asks the vault. `POST /api/v1/credential-logins/{assetId}/vault-check` (202 `{ checkId }`; rate limit 10 per user per 10 minutes and 60 per tenant per hour, `429 VAULT_CHECK_RATE_LIMITED`) inserts one Pending row per (tenant, pair) into `security.CredentialPresenceChecks` (an existing Pending row's id is returned instead) and `GET .../vault-check` reads the latest row (`notChecked`, `Pending`, `Done` or `Failed`, with `Present`, `Absent` or `Unknown`); creating a login queues one. The Credential Broker's hosted service (beside the lease reaper) claims Pending rows (oldest first, batches of ten, atomic `UPDATE ... OUTPUT` with `READPAST`, every 3 seconds), **re-validates every row before any vault call** (both segments pass the naming rule, the tenant has a registry row for the pair, the requester is a user of that tenant: otherwise the row ends Failed / Unknown with no vault call), asks the backend for **existence only** and writes the answer; a Pending row older than 5 minutes is closed Failed / Unknown. **Any error, timeout or permission problem is Unknown, never Absent.** Per backend:

| Backend | Existence by | Present when | Absent when |
|---|---|---|---|
| HashiCorp dynamic | `GET v1/<LeaseMount>/roles/<role>`, status only (the body is discarded unread) | 200 | 404 |
| HashiCorp static KV v2 | `GET v1/<mount>/metadata/<prefix>/<name>` (never `/data/`) | the current version exists and is not deleted or destroyed | 404, or a deleted or destroyed current version |
| Azure Key Vault | the secret's **versions listing** `GET secrets/<name>/versions` (never `GET secrets/<name>`, which returns the value) | the newest version is enabled and not past `exp` | 404, an empty listing, a disabled or expired newest version |
| CyberArk Conjur | the **resource** `GET resources/<account>/variable/<id>` (never `/secrets/`) | the JSON has a non-empty `secrets` array | 404 (residual risk: Conjur also answers 404 for a variable the identity may not see) |
| Development | the credentials file plus configuration | every field of the row is non-empty | no row |

The Broker's vault identity therefore needs **metadata or list rights, never a new value right**. Add to the Broker's policy: HashiCorp `path "database/roles/t*" { capabilities = ["read"] }` (the dynamic branch; the static branch needs only the `secret/metadata/<Broker prefix>/*` read it already has), Azure `Key Vault Secrets User` already covers list-versions for the entry's own secret, Conjur `read` on the variable (already granted for version metadata). **The Platform API needs no right on `credentials/*` at all.** The answer is shown only to a caller who may see the asset (the usage route's rules), the request is rate limited and audited (`credentials.login.vault-check-requested` on the Platform API, `credentials.login.vault-checked` on the Broker, neither holding the entry name, a path or a value), so the check is not an oracle for another tenant's entries; the threat note lists the residual risks.

**At run time (R3-B5, SE-R05).** A link whose login is not in the vault can still be linked and approved. When the lease is requested, the Broker decides `LoginNotInVault` **only from the backend's own not-found answer, after every policy check** (run, link, provenance, scope, hosts, quota): `403` with code `LOGIN_NOT_IN_VAULT` and the fixed detail "The login for this connection is not in the vault yet." (audited before the 403). A dynamic `creds/<role>` call answered `400 "unknown role"` or `404` is that not-found answer (confirmed against the adapter test stub). Any other backend failure stays the generic `503`. The Runner maps it on the project-link refusal path (not retried, not shown to the model, the node fails `Validation`) with **"The login `<login name>` is not in the vault yet. Ask your vault team to store it at `<vault entry name>`."**, the entry name built from the link's frozen pair (it is never logged and never put in a span; it appears only in the step error). An email intake cycle pauses with `LOGIN_NOT_IN_VAULT`.

**Development: playing the vault team.** `scripts/dev-add-vault-login.ps1 -EntryName credentials/<tenant id>/<target>/<scope>` (or `-TenantId -TargetType -Scope`; `scripts/dev-add-vault-login.sh <entry name>`) prompts for the username and, with no echo, the password, and writes or replaces the row in `scripts/.logs/dev-logins.json`, atomically, under the same lock-file convention. No parameter carries a value; it refuses unless the environment is Development, only writes inside `scripts/.logs` (no links), validates the tenant GUID and both segments, never prints a value and never overwrites a file that is not valid JSON. The Broker re-reads the file when it changes, so no restart is needed.

Known limits and the deferred findings are listed in the threat model (section 5) and in `docs/platform-status.md`.

## Logical names

| Name | Holds | Used by |
|---|---|---|
| `artifacts/kek-ring` | key ring (JSON), two keys | Runner, Platform API (read) |
| `artifacts/s3-access-key`, `artifacts/s3-secret-key` | static S3 keys, only when there is no workload identity | Runner, Platform API |
| `llm/provider-kek-ring` | key ring (JSON), two keys | LLM Gateway hosts |
| `service-auth/runner-private-key` | PEM key set (JSON), two RSA 2048 or larger private keys (a single PEM still works) | Runner only |
| `service-auth/runner-public-key` | PEM key set (JSON), the two matching public keys (a single PEM still works) | Platform API (read at start from configuration, then followed live); the Credential Broker reads its own copy under its own prefix |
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
| Credential Broker | only its own prefix (`credentials/*` and `service-auth/runner-public-key` under `Secrets:Broker:<provider>:PathPrefix`), `db/broker-connection` under the platform prefix, `observability/otlp-headers`, and (HashiCorp) the lease mount | every other platform secret, above all `service-auth/runner-private-key` |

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
path "secret/data/broker-credentials/*"                    { capabilities = ["read"] }   # credentials/* and service-auth/runner-public-key
path "secret/metadata/broker-credentials/*"                { capabilities = ["read"] }
path "secret/data/agentplatform/db/broker-connection"      { capabilities = ["read"] }
path "secret/data/agentplatform/observability/*"           { capabilities = ["read"] }
path "database/creds/*"                                    { capabilities = ["update"] }
path "database/roles/t*"                                   { capabilities = ["read"] }   # the existence check of a dynamic login (R3-B4): the role, status only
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
