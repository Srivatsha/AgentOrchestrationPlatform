# Platform audit

Status: built in `build-connector-credentials` part 1b (merged at `03c9da80`) for the credential paths. `build-platform-audit`
(merged at `12b0d1e9`; threat note `docs/architecture/threat-models/platform-audit.md`) moves every
security-sensitive Platform API action onto it: see section 6a (event types), 6b (required versus best effort), 6c (legacy tables)
and section 9 (filters, CSV export, CC-F08 field visibility).

Owner requirement (2026-11-18): *"Make sure extensive audit logs are written. Capture the caller, called IP, machine name,
caller identity and other additional fields."*

## 1. What it is

One shared, append-only, tamper-evident audit store with one writer seam.

| Piece | Project | Role |
|---|---|---|
| Event model, allow-list catalog, secret guard, hash arithmetic | `src/Audit/AgentPlatform.Audit.Domain` | Pure rules and data. |
| Seams and services | `src/Audit/AgentPlatform.Audit.Application` | `IAuditWriter`, `IAuditReader`, `IAuditVerifier`, `IAuditPurgeJob`, `IAuditCallerContextAccessor`, `IAuditCoalescingWriter`, `IAuditBackgroundSink`, `IAuditStore` (port). No ASP.NET, no SQL. |
| SQL store, hosted services, DI | `src/Audit/AgentPlatform.Audit.Infrastructure` | `SqlAuditStore`, buffer pump, purge and coalescing services, `AddPlatformAuditing`. |
| Caller context from HTTP | `src/Audit/AgentPlatform.Audit.AspNetCore` | Real remote IP, trusted-proxy forwarding, validated claims, signed host claim. |
| Admin read API | `src/Audit/AgentPlatform.Audit.Api` | `GET /api/v1/audit/events`, composed into the Platform API. |
| Secrets adapter | `src/Audit/AgentPlatform.Audit.SecretsAdapter` | Adapts the secrets seam's `ISecretAuditSink`, so Secrets and Audit do not depend on each other. |
| Tests | `tests/AgentPlatform.Audit.Tests` plus host tests in the Broker, Platform API (WebApiGateway) and AgentRunner suites | Real SQL, real implementations. |

Migration `0050_Audit_PlatformAudit.sql` creates schema `audit`, `audit.AuditEvents`, `audit.AuditPurgeAnchors`, the governed
procedure `audit.PurgeOldEvents`, the roles and the permission `audit.read`.

## 2. The writer API (what components call)

```csharp
public interface IAuditWriter
{
    Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default);   // throws AuditWriteException
}
```

`AuditEvent` carries `Category`, `EventType`, `Outcome` (Granted, Denied, Error), `ReasonCode`, and the typed facts
(`TenantId`, `ProjectId`, `RunId`, `WorkflowId`, `WorkflowVersionId`, `NodeId`, `TargetSystem`, `TargetType`, `ScopeName`, `Role`,
`LeaseId`, `RequestedTtlSeconds`, `GrantedTtlSeconds`, `VaultProvider`, `DurationMs`), `Attributes` (allow-listed JSON object),
and optionally an explicit `Caller` (`AuditCallerContext`) and `OccurredAt`. When `Caller` is null the **ambient** context is used:
the current HTTP request, else an explicit scope (`IAuditCallerContextAccessor.Use`), else the system context of the process
(PrincipalType Service, ClientId `system:<service>`).

`AppendAsync` returns when the row is committed. It throws `AuditWriteException` with `Reason` = `Refused` (catalog or guard),
`StoreFailure` or `Timeout`. What a failure means is the **caller's decision**:

* a **grant** (an action that gives something away) must treat a failed audit write as a failed action. The Broker writes the
  grant's audit as *required*: on failure the backend lease is revoked, the lease record is closed and nothing is issued;
* a **denial** must still be returned: log the failure (the writer already counts it) and carry on.

Other seams: `IAuditCoalescingWriter` (one row per key and window, plus a summary row), `IAuditBackgroundSink` (fire-and-forget
through a bounded in-memory buffer; use it for events produced before the database is reachable).

## 3. Event types: the allow-list and how a component adds one

Every event type is registered with its **category** and its permitted **attributes** (name, kind, maximum length, loggable
flag). Kinds: string (with maximum length), int, bool, guid, SHA-256 digest (64 hex characters).

An event is **refused at write time** (the write fails with `AuditWriteException(Refused)`) when: the event type is unknown, the
category differs from the registered one, an attribute name is not declared, a value has the wrong kind or is too long, or any
string (attribute values and the typed text columns) is secret-shaped. The refusal message names the attribute, never the value.

To add event types, a component registers them **in its own composition**, before the host is built:

```csharp
public sealed class MyAuditEventTypes : IAuditEventTypeProvider
{
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of("approvals.task.resolved", "approvals",
            AuditAttributeSpec.Text("decision", 20, loggable: true),
            AuditAttributeSpec.Identifier("taskId")),
    };
}

services.AddSingleton<IAuditEventTypeProvider, MyAuditEventTypes>();     // or services.AddAuditEventTypes(new MyAuditEventTypes())
```

The catalog is assembled once from the built-in types (`audit.purged`, `audit.read`) plus every registered provider.
Re-registering an identical definition is a no-op; a different shape under the same name is refused at start-up.
A connection submission replaced by its submitter's (or an Admin's) resubmission is audited as action Withdrawn (`connectors.connection.submission-withdrawn`) with reason `REPLACED_ON_RESUBMIT`, while its row becomes Superseded.

Registered today: Broker (`broker.*`, see section 6), Runner (`runner.connector.secret-delivered`), secrets (`secrets.*`), audit (`audit.*`), and (connection wizard part A1, Platform API) `credentials.allowed-host.added|approved|removed` (retired: still registered so old records stay readable, written by nothing since build-destination-simplification, not yet merged, 2026-11-20) and `connectors.test.requested`, and (part A2) `connectors.discovery.requested` (kind, connection, job, host only), `connectors.connection.submitted|approved|submission-withdrawn` (ids and the manifest and revision digests), `connectors.connection.tools-generated`, and from the Runner `runner.connector.fetch-completed` (kind SampleRequest, ImportByUrl or, for the Browser start-page open, BrowserOpen; job, host only, bytes read, `credentialUsed`).

Project connections part B (build-project-connections-b, slice B3a, Platform API):

- `connectors.query.test-requested` (category connectors; attributes connectionId, revisionId, jobId, queryTextSha256, parameterCount, sampleValueCount). A query test request is written REQUIRED and BEFORE the job row exists (SE-B09): no audit row, no job, 503. Granted when accepted; Denied with a fixed reason code for `QUERY_INVALID` (and `SQL_REQUIRED`, `SQL_TOO_LONG`, `SAMPLE_VALUES_INVALID`, `SAMPLE_VALUES_TOO_LARGE`, `PARAMETERS_TOO_LARGE`), `NOT_FOUND`, `CONNECTION_NOT_ACTIVE`, `CONNECTION_ARCHIVED`, `DEFINITION_NOT_OWNED`, `NOT_RELATIONAL`, `CONNECTION_CHANGED`, a refused insert (an open job) and `QUERY_TEST_RATE_LIMITED` / `TEST_RATE_LIMITED`; a 403 is the coalesced `access.authorization.denied` row. `queryTextSha256` is the lower-case hex SHA-256 of the UTF-8 query text: the pointer into the retained payload row, which is the forensic record. The record NEVER holds the SQL text, a sample value, a row or a login.
- `connectors.query.test-read` (category connectors; revision cycle 1; written by the audited-endpoint pipeline for `GET /api/v1/connections/{id}/query-tests/{jobId}`; attributes connectionId, jobId, outcomeCode, rowCount, expired). Best effort (not required). Granted when the requester read their own result; a 404 (another user's, another connection's, a missing or non-QueryTest job) and a 403 are Denied rows from the same pipeline. NEVER a row, a cell, a column name, the SQL text or a sample value: only ids, the fixed outcome code, a count and a flag. The route is in the architecture test's sensitive-GET list.
- `catalog.connection.draft-saved` with variant `data` (the Data tab saves: PUT data-items/queries, POST data-items/tables, DELETE data-items/{key}): action, key or dot-joined keys, keyCount, itemCount, definitionVersionId; a refused save (`QUERY_INVALID`, `OPERATION_KEY_REUSED`, `DATA_ITEM_REQUIRED`, `CONNECTION_ARCHIVED`, `DEFINITION_NOT_OWNED`) is the same type Denied with its code. `POST queries/check` is NOT audited (pure: no data is read, nothing is stored; it is rate limited at 60 per user per minute).
- D5 / SE-B10 refusals (a published operation key reused with other content, `OPERATION_KEY_REUSED`) are Denied rows of the route's own type: `catalog.connection.draft-saved` (data, legacy and relational variants), `catalog.connector-definition.draft-saved`, `catalog.connector-definition.imported` and `catalog.connector-definition.version-published`. The approval-side re-check (slice B3b) is below.
- `connectors.connection.approved` (slice B3b, SE-B09; project connections part b): the Granted record now also carries `queriesAdded`, `queriesRemoved` and `itemsAdded` (counts of the queries and the tables or views the approval adds or removes, computed from the submitted Draft against the newest Published version) and `queryKeysAdded` / `queryKeysRemoved` (the operation keys, comma separated, at most 1,000 characters, cut at a key boundary; a key text the secret guard flags becomes the fixed marker `[withheld: secret-shaped]`; keys are not secrets). Never the SQL text, an input name or value, or a column. The owner removed the acknowledgement tick on 2026-11-27, so there is **no** `writableLoginAccepted` attribute and no accept flag on the approve body. New Denied reasons of the same type: `OPERATION_KEY_REUSED` (400, the Draft changes what an ever-published key reads: re-checked at approval over every version with `PublishedAt` set, under the definition row lock) and `WRITABLE_LOGIN_NOT_ALLOWED` (409, the owner's read-only rule: the submission adds or changes a query and the newest write-rights result for the revision being activated reports that the login can change data (`LOGIN_CAN_WRITE`, `LOGIN_CAN_ALTER`, `LOGIN_CAN_EXECUTE`, `LOGIN_IS_SYSADMIN`), is unknown (`LOGIN_RIGHTS_UNKNOWN`), or does not exist). Both are written best effort after the refusal and before any Granted record, so a refused approval never has a Granted row; a refusal found only inside the approval transaction is an Error row with the same code after the Granted record, as every other in-transaction refusal.
### The secret-shaped guard

`AuditSecretGuard` reuses the platform's existing definitions (the tool catalog's `SecretLikeContent` value rules and the
production secret guard) and the shapes of the vault chunk: JWT, PEM block header, `Bearer`/`Basic` prefix, AWS access key,
connection-string passwords and fragments (`Password=`, `Server=...;`), `password=`/`secret:`/`api_key=` assignments,
`token=`, `sig=` parameters, base64 runs of 40+ characters, hex runs of 32+, vault path prefixes (`secret/data/`, `kv/data/`,
`vault://`, `sys/leases/`, `database/creds/`, `credentials/<guid>-`), LLM provider key prefixes (`ProviderApiKey`, PA-F13: `sk-` plus
16 or more of `[A-Za-z0-9_-]`, `AIza` plus 30 or more, `gsk_`, `xai-` and `hf_` plus 20 or more alphanumerics, each not preceded by a
letter or digit, so `risk-...` or `task-...` identifiers still pass), plus literal fragments from `Audit:ForbiddenFragments`
(set it to the configured vault path prefix). False positives are accepted: fix the call site, never loosen the guard. A regex
timeout counts as a match. Network fields the *attacker* chooses (user agent) are **sanitized** (control characters removed,
truncated), not guarded, so a hostile header cannot suppress its own audit row. Caller-chosen scope names in the Broker that are
secret-shaped are replaced by a fixed marker so the denial of that very request can still be recorded.

## 4. What is recorded (every column of `audit.AuditEvents`)

Event: `ChainId`, `Sequence`, `EventId`, `OccurredAtUtc` (datetime2(7)), `Category`, `EventType`, `Outcome`, `ReasonCode`,
`CorrelationId`, `TraceId`.

Subject: `TenantId` (nullable: authentication failures have none), `ProjectId`, `RunId` (**no foreign key**, so a denial for an
unknown run is recorded), `WorkflowId`, `WorkflowVersionId`, `NodeId`.

Caller (who and from where):
`PrincipalType` (User, Service, Anonymous), `ServiceAccountId`, `ClientId`, `UserId`, `PersonaAtTime`, `TokenId` (`jti`),
`TokenIssuer`, `TokenAudience`, `CallerIp`, `ForwardedFor`, `CallerHostReported`, `UserAgent`.

Called side (who answered): `CalledMachine`, `CalledProcessId`, `CalledService`, `CalledServiceVersion`, `CalledEndpoint`.

Target and decision: `TargetSystem`, `TargetType`, `ScopeName` (tenant-bound), `Role`, `LeaseId`, `RequestedTtlSeconds`,
`GrantedTtlSeconds`, `VaultProvider` (provider **name** only), `DurationMs`.

Event-specific: `Attributes` (`nvarchar(max)`, `ISJSON` check, canonical sorted-key JSON, allow-listed per event type).
Integrity: `PrevHash`, `Hash` (`binary(32)`).

### Never recorded

Secret values; vault paths or key ids (the `kid` is never read; the token id `jti` is); tokens or any part of one; the email,
display name or any personal data of a person; query strings (the called endpoint is address and path only); the body of a
request or response; connection strings; cached secret reads (see section 8). The `audit.hash` and loggable attributes are the only
derived values in the log line.

### Caller-context rules

* **`CallerIp`** is `HttpContext.Connection.RemoteIpAddress`: the real peer of the connection (IPv4-mapped IPv6 is unmapped).
* **`ForwardedFor`** is recorded **only when the immediate peer is in `Audit:TrustedProxies`** (IP addresses and CIDR ranges);
  the header is walked from the right, trusted hops are skipped, the first untrusted hop is recorded. From any other peer the
  header is ignored completely and the column is NULL. An unparsable hop yields NULL.
* **`CallerHostReported`** is the signed `host` claim of a Runner service token (the machine name the signer **asserted**). It is
  named "reported" because nothing verifies it: no reverse DNS, never used for a decision. The claim is optional on validation
  (Broker and Platform API accept tokens with and without it). The Runner's `ServiceTokenIssuer` adds it in both `Mint` and
  `MintForBroker`.
* **Identity** (`ClientId`, `TokenId`, issuer, audience, tenant, user id, persona) is read only from claims the authentication
  already **validated**. An unauthenticated request is `Anonymous` with none of these.
* **Called side** is this process: `Environment.MachineName`, process id, service name (`Audit:ServiceName` or the entry assembly)
  and the informational version, and the listening address and the matched **route template** (since `build-platform-audit`; a path
  segment can carry a name such as an asset name; the raw path only when no endpoint matched).
* `ServiceAccountId`: the Broker's authorization handler resolves the account and hands its id to the context through
  `HttpContext.Items[AuditHttpItems.ServiceAccountId]`; other hosts can do the same.
* Outside HTTP (Runner, background services) build the context with `AuditCallerContextBuilder` (`ForSystem()`, `ForService(clientId, tenant, correlationId)`)
  and make it ambient with `IAuditCallerContextAccessor.Use(context)`, or pass it as `AuditEvent.Caller`.

### Personal data: why only the user id

The table is append-only, so anything written to it cannot be erased. `UserId` (and the persona *names*) resolve to a person
only through IdentityAccess; if that person is erased, the audit row stays meaningful and holds no personal data. Putting the
email (or an IP-derived name) in the row or in the hash payload would create a retention-versus-erasure conflict. IP addresses
are operational security data kept for the retention period only (section 7).

## 5. Integrity

### Hash chain

`Hash = SHA-256( PrevHash (32 bytes) || UTF-8( canonical serialization of the row's own fields ) )`. The canonical text is
`AUDIT-v1`, then every field in a fixed order as `name=length:value` (null as `name=~`), timestamps as UTC with 7 fractional
digits, GUIDs lower-case, numbers in invariant form. The length prefix makes the encoding unambiguous. Strings are truncated to
the column width **before** hashing, so what is hashed is exactly what is stored. The first row of a chain has `PrevHash` = 32 zero bytes.

### One global chain (decision) and its limits

**Decision: one global chain (`ChainId = 1`).** Reasons: authentication failures have no tenant, so a per-tenant chain would
need a second chain for them anyway; one verifier and one anchor are simpler to operate and to explain to an auditor; the
volume of the credential paths (a few events per run step) is far below the limit below.

**Serialization.** Every append runs in one transaction: `sp_getapplock` (Exclusive, owner Transaction, resource
`audit-chain-<id>`), read the head (newest row, else the purge anchor, else genesis), `Sequence = head + 1`, insert, commit
(which releases the lock). Concurrent writers cannot fork the chain (tested with 50 parallel writers). No `UPDATE` right is
needed, which keeps the table append-only for the application role.

**Throughput limit.** One committed transaction at a time per chain: expect a few hundred events per second on a local SQL
Server (each append is four round trips and one commit). A lock wait beyond `Audit:ChainLockTimeoutMs` (10 s) fails the append
with `Timeout`; the caller decides (grants fail closed).

**Sharding path.** `Audit:ChainId` is the chain a host appends to and verifies. When one chain is not enough, give each shard
(for example each host group or each tenant range) its own chain id; each chain is verified independently; the admin API and
the SIEM already carry the tenant. No schema change is needed (`PK (ChainId, Sequence)`); the purge procedure and anchors are per chain.
The read API reads the host's configured chain; reading across shards needs a union in the reader (not built).

### Verification

`IAuditVerifier.VerifyAsync(range)` streams the chain in order and reports the **first broken row** and the kind:
`HashMismatch` (a row was edited, or two rows swapped positions), `PrevHashMismatch` (a link does not match, even if the row's own
hash was recomputed), `SequenceGap` (a row was deleted from the middle), `AnchorMismatch` (the oldest remaining row does not
follow the purge anchor). Tests cover an edit, a delete, a reorder and a forged link. A truncation of the **newest** rows
cannot be seen by the chain alone; record the head hash externally (the structured log line carries `audit.hash` and
`audit.sequence`, so the SIEM holds an independent copy). An operator can run it from a test, a REPL or a hosted check by resolving `IAuditVerifier`.

### Append-only at the database permission level

`app_role` (every service login derives from it; `app_user` is its test member) gets `SELECT, INSERT` on `audit.AuditEvents`
and `SELECT` on `audit.AuditPurgeAnchors`. `UPDATE`, `DELETE` and `ALTER` (the `TRUNCATE` right) are **DENIED** on both, and
`INSERT` is denied on the anchors. Tests execute as `app_user` and prove each denial.

## 6. Where it is used (this chunk)

**Credential Broker** (category `credentials`, service `credential-broker`)

| Event type | When | Outcome and reason |
|---|---|---|
| `broker.lease.granted` | a lease was issued | Granted; lease id, requested and granted TTL, vault **provider name**. **Required** write. |
| `broker.lease.denied` | policy denied | Denied; reason = every `CredentialDenyReason` (RunNotFound included; project links add `ProjectNotLinked`, `OperationNotAllowed`, `LinkLoginInvalid`, with the `linkId` and `linkRevisionId` attributes once a link was found; revision 3 adds `LoginNotInVault`: every policy check passed and the backend says the login's entry does not exist, written BEFORE the 403 `LOGIN_NOT_IN_VAULT`, never naming the entry). |
| `broker.lease.failed` | issuance failed after policy | Error; BackendFailed, RecordWriteFailed, AuditWriteFailed. |
| `broker.lease.revoked` | revoke | Granted (`Revoked`, `AlreadyRevoked`) or Error (`BackendRevokeFailed`). |
| `broker.lease.revoke-denied` | unknown or foreign lease | Denied; LeaseNotFound or LeaseNotOwned (the HTTP answer is one 404). |
| `broker.lease.reaped` | the reaper closed an expired lease | Granted; system principal `system:credential-broker`. |
| `broker.probe.granted` | a run-less probe lease was issued for a claimed connection test (`POST /credentials/probe`) | Granted; lease id, granted TTL, vault **provider name**; attributes `connectionTestId` and `submitted` (the Draft's real submission state, Option 2) and, for a relational QueryTest job (project connections part b, SE-B02), `purpose` = `QueryTest`; `RunId` NULL. **Required** write: a failed write revokes the backend lease, closes the record and issues nothing. |
| `broker.probe.denied` | policy denied a probe lease | Denied; reason `ProbeNotAvailable` (unknown, foreign, unclaimed, finished, scope-less or discarded-revision test: one reason, one HTTP answer), `HostNotAllowed` (the revision's host is not on a bound scope's allowed-hosts list, or a Draft on a scope with no list; attributes `revisionState` and `hostPolicy` carry the refusal code), `ProbeLeaseOutstanding`, `ProbeCapExceeded`, `QueryTestCapExceeded` (a relational query test lease past the tenant's own hourly cap `QueryTestMaxPerTenantPerHour`, default 100; attribute `purpose` = `QueryTest`; SE-B03), `QuotaExceeded`. A QueryTest job on a Draft revision is the single `ProbeNotAvailable` denial (SE-B01). Carries the token's tenant and the requested test id; no scope (the request supplies none). |
| `broker.probe.failed` | probe issuance failed after policy | Error; BackendFailed, RecordWriteFailed, AuditWriteFailed. |
| `broker.auth.failed` | authentication or authorization failure | Denied; TokenMissing, TokenInvalid, TokenExpired, WrongAudience, UserToken, PermissionMissing, AccountInactive, AccountUnknown. |

**Project connections (`build-project-connections`, merged 2026-11-27, `f2cbe111`).**

| Event type (category) | When | Attributes and outcome |
|---|---|---|
| `connectors.link.requested`, `.change-requested`, `.approved`, `.rejected`, `.withdrawn`, `.removed` (`connectors`) | a link action on the Platform API; required (Granted before the change, no row means no change and 503), Denied rows for PROJECT_ADMIN_REQUIRED, MAKER_CHECKER, LINK_EXISTS, CHANGE_PENDING, LOGIN_KIND_NOT_ACCEPTED, LINK_CHANGED, ALREADY_DECIDED, and (slice L3, owner revision 2026-11-27) `WRITABLE_LOGIN_NOT_ALLOWED` on `.approved` (a Relational connection whose scope can use queries and whose link login has no read-only check bound to the revision's pair and the connection's Active destination: the early refusal writes only the Denied row, no Granted row; a refusal found inside the approval transaction follows the Granted row with a Denied row) | `linkId`, `revisionId`, `connectionId`, `assetId`, `targetType`, `scopeName` (a pointer, never a vault path), `dataScope`, `operationCount`, `changeKind`; the project is the typed `ProjectId` column. |
| `connectors.link-login.check-requested` (`connectors`; project connections part b slice L3) | a write-rights check of a link revision's own login was requested (`POST /api/v1/connection-links/revisions/{revisionId}/login-checks`, connectors.publish); required: Granted BEFORE the job row exists (no row, no job, 503). Denied rows (same type) for `LINK_TARGET_NOT_FOUND` (a foreign or missing revision), `CONNECTION_ARCHIVED`, `NOT_RELATIONAL`, `CONNECTION_NOT_ACTIVE`, `LINK_LOGIN_NOT_AVAILABLE` (revision not Pending or Approved, link removed, no pair, or the connection has no login of its own), `JOB_OPEN`, `TEST_RATE_LIMITED`, `LINK_LOGIN_CHECK_RATE_LIMITED` (the limit refusals write only a Denied row: no Granted row, no job) | the link attributes above plus `jobId`; the project is the typed `ProjectId` column. Never a vault path, a login value, a server or a driver message. The Runner's own record of the finished check is `relational.link-login.checked`. |
| `credentials.login.stored`, `credentials.login.replaced` | RETIRED by revision 3 (a login added or replaced with a value written to the vault) | stay registered so old rows read; gained the `projectId` attribute earlier. `stored` is never written again. `replaced` now records only the refused retired call: `PUT /credential-logins/{assetId}` answers 410 and writes one Denied row with reason `LOGIN_REPLACE_RETIRED`, carrying only the asset id (never a value; the body is not read). |
| `credentials.login.created` (`credentials`; revision 3, owner 2026-11-26) | `POST /api/v1/credential-logins`: a login POINTER was created (the scope row and the Credential asset with its kind). **Nothing is written to the vault and no value is taken.** Required: Granted before anything is created (no row, nothing created, 503) | `targetType`, `scopeName`, `kind` (UsernamePassword, Microsoft365App or ApiCredential), `projectId` (a project login) in the typed column and the attribute; the tenant and the user are the record's own columns; no `assetId` on the Granted row (the asset does not exist yet). **Denied** with a fixed reason: `LOGIN_TYPE_NOT_SUPPORTED`, `LOGIN_INVALID`, `LOGIN_KIND_NOT_ACCEPTED`, `LOGIN_VALUES_NOT_ACCEPTED` (a body that carried a value: nothing about the value is recorded, not even the member name), `LOGIN_SCOPE_EXHAUSTED`, `LOGIN_RATE_LIMITED`, `LOGIN_NAME_TAKEN`, `PROJECT_ADMIN_REQUIRED`, `NOT_FOUND`. **Error** with a fixed code after the Granted row: `SCOPE_CONFLICT`, `ASSET_CREATE_FAILED`, `LOGIN_NAME_TAKEN`. Never a username, password, connection name, login name, vault entry name or path. |
| `credentials.login.vault-check-requested` (`credentials`; revision 3) | `POST /api/v1/credential-logins/{assetId}/vault-check`: a person asked whether a login is in the vault. Required Granted (written before the check is queued), Denied `VAULT_CHECK_RATE_LIMITED` (best effort) | `targetType`, `scopeName`, `assetId`, `projectId`; never the entry name. A 403 or 404 on the route is the pipeline's own Denied row. |
| `credentials.login.vault-checked` (`credentials`; revision 3; written by the Credential Broker, best effort) | the Broker closed a queued check | typed `TargetType` and `ScopeName` columns, attributes `checkId` and `result` (Present, Absent or Unknown); Granted for a closed check, Error with reason `Invalid` for a row that failed the Broker's re-validation (no pair is recorded then). **Never** the vault entry name, a path, a vault message or a value. |
| `broker.lease.granted` and `broker.probe.granted` (intake cycles) | a lease a project link decided | The typed `ScopeName` and `TargetType` columns hold the **ISSUED** pair (the link's frozen pair); attributes `linkId`, `linkRevisionId`, and the pair the caller asked for as `requestedTargetType` and `requestedScopeName`. The legacy `security.CredentialAuditLog` issuance row also holds the issued pair, its reason text names the link, the revision and the requested pair. |
| `broker.lease.denied`, `.failed`, `broker.probe.denied`, `.failed` | a link denial or a failure after a link was found | `linkId` and `linkRevisionId` when a link was found; reason `ProjectNotLinked`, `OperationNotAllowed` or `LinkLoginInvalid` (Denied). The HTTP 403 never names the pair, the link or the project. |
| `runner.connector.secret-delivered` (`credentials`), `runner.database.login-delivered`, `browser.secure-text.lease-granted`, `runner.mailbox.credential-delivered` | a delivery for a lease a link decided | the scope column (mailbox: the `scopeName` attribute) is the **ISSUED** scope name; attributes `linkId` and `linkRevisionId`. |
| `runner.connection.link-refused` (`credentials`) | the Runner's link gate (or the Broker's matching 403) refused a connection-backed call; **best effort** (a failed write never changes the refusal) | Denied; reason `PROJECT_NOT_LINKED`, `OPERATION_NOT_ALLOWED` or `LINK_LOGIN_INVALID`; typed `TenantId`, `ProjectId`, `RunId`, `NodeId`; attributes `connectionId`, `toolVersionId`, `operationKey` (screened by the secret guard), `projectId`. |
| `relational.query.tested` (`relational`; project connections part b, SE-B09; written by the Runner through `IRelationalUsageRecorder`) | a query test job finished, any outcome (a maker test-ran one SELECT from the execution zone) | **Required** and written BEFORE the result (`ResultJson`) is stored: if the write fails the job ends `Failed` with outcome `AUDIT_UNAVAILABLE` and no row is stored. Granted for `OK`, Error with the outcome code as the reason otherwise (a query that is not read-only, a payload that fails its integrity check, `DB_*` codes, `OBJECT_TYPE_NOT_ALLOWED`, `QUERY_TEST_PAYLOAD_MISSING`). Fixed attributes only: `connectionId`, `revisionId`, `jobId`, `requestedBy`, `queryTextSha256` (the 64-character SHA-256 digest of the query text, the pointer to the retained payload row), `columnCount`, `rowCount`, `truncated`, `loginCanWrite` (the write-right probe of the same run, SE-B11; absent when not probed); the duration is the elapsed milliseconds. **Never** the query text, a parameter or sample value, a column name, a row or cell, a driver message, a server or a login (the usage record has no field that can hold one). |
| `relational.link-login.checked` (`relational`; project connections part b, owner revision 2026-11-27; written by the Runner through `IRelationalUsageRecorder`) | a link login check job finished, any outcome (the Runner connected to the connection's Active destination with a project link revision's own login and read its write rights; no data is read) | **Required** and written BEFORE the job is completed: if the write fails the job ends `Failed` with outcome `AUDIT_UNAVAILABLE`, no warnings and no evidence hash. Granted for `OK`, Error with the outcome code as the reason otherwise (`LINK_LOGIN_NOT_AVAILABLE` for a job that was no longer eligible and never connected, `DB_*` codes, `LOGIN_NOT_IN_VAULT`, `ENGINE_NOT_AVAILABLE`; a platform-target refusal is audited with its real code and shown generically). Fixed attributes only: `connectionId`, `revisionId`, `linkId`, `linkRevisionId`, `jobId`, `requestedBy`, `loginCanWrite` (true or false only when the rights were actually read; absent for a failed probe, `LOGIN_RIGHTS_UNKNOWN`, or a check that did not connect); the duration is the elapsed milliseconds. **Never** a pair or scope name, a login, a server, a driver message or a warning list. The Broker's lease for it is the usual `broker.probe.granted` with the `relationalJobId`, `linkId` and `linkRevisionId` attributes, `purpose` = `LinkLoginCheck` and the issued and requested pairs; a refusal is `broker.probe.denied` (`ProbeNotAvailable`, or `LinkLoginCheckCapExceeded` with purpose `LinkLoginCheck`), and the Runner's delivery record `runner.database.login-delivered` says purpose `LinkLoginCheck` with the issued scope name and the link ids. A step refused at run time because the newest matching check says the login can change data is the existing best-effort `runner.connection.link-refused` with reason `WRITABLE_LOGIN_NOT_ALLOWED`. |
| `table.preview.read` (`artifacts`; build-tabular-file-reading T3b, not yet merged; written by `POST /api/v1/projects/{projectId}/table-preview`, the Studio sample-file preview) | an author previewed a CSV or xlsx sample file (one record per request that reached the route) | **Granted is required** and written BEFORE any row is returned: if the write fails the answer is 503 and no row leaves. **Denied** by the request pipeline for refusals after authorization: project missing or unreachable (`PROJECT_NOT_ACCESSIBLE`), `PREVIEW_RATE_LIMITED`, `PREVIEW_BUSY`, `PREVIEW_TOO_LARGE`, `PREVIEW_FILE_TOO_LARGE`, `PREVIEW_BAD_REQUEST`, `PREVIEW_OPTIONS_TOO_LARGE`, `PREVIEW_OPTIONS_INVALID`, `PREVIEW_UPLOAD_TIMEOUT`; a 403 for a missing `workflows.author` is the usual `access.authorization.denied` record. **Error** (best effort, written by the route) for a file problem, with the step's stable code as the reason (the answer is still 200 with `error` set). Typed: `TenantId`, `ProjectId` (the route's project). Attributes: `sizeBytes`, `format` (`csv` or `xlsx`), `rowCount`, `columnCount`, `skippedCount`, `errorCode`. **Never** a file name, sheet name, header, cell value or message text. |
| `runner.file.table-read` (`artifacts`; build-tabular-file-reading, not yet merged; written by the Runner's `file.read_table` step through `ITableReadAudit`) | a CSV or xlsx artifact was read into rows (one record per read, any outcome) | **Granted is required** and written BEFORE the rows are returned: if the write fails the step fails `FILE_UNAVAILABLE` (Transient) and no rows are returned. **Denied** (best effort; the refusal is returned unchanged) for `FILE_NOT_FOUND`, `FILE_UNSAFE`, `FILE_MACROS` and `FILE_ENCRYPTED`; **Error** (best effort) for every other code; the reason code is the step's stable code. Typed: `TenantId`, `ProjectId` (the RUN's project, never the artifact row's), `RunId`, `NodeId`, `DurationMs`. Attributes: `artifactId` (the requested id), `sourceKind` (`Run` or `EmailAttachment`), `intakeMessageId` (email only), `format` (`csv` or `xlsx`), `sizeBytes`, `rowCount`, `columnCount`, `skippedCount`, `truncated`. On `FILE_NOT_FOUND` the ONLY attribute is `artifactId`, so the record never tells a foreign or expired artifact from a missing one. **Never** a file name, sheet name, header, cell value, key or message text. |

Never recorded in any of them: a username, a password, a vault path, a key id, a secret name other than the pair's scope-name pointer. The migration `0070` writes no audit rows; `Origin = CarriedOver` is the record.

*Authentication failures are coalesced*: the first failure of a (source group, reason) pair in a window
(`Audit:CoalesceWindowSeconds`, 10 s) is written at once; further ones in the window only count; when the window closes one
**summary row** of the same type carries `suppressedCount`. The source group is the IPv4 address, or the /64 prefix of an IPv6
address. A request that lands after its window closed and before the flush writes the old window's summary row first, so a
sustained flood loses no count. Across ALL sources at most `Audit:CoalesceMaxImmediatePerWindow` (default 100, 0 = off) first
rows are written per window; beyond that an occurrence only increments a counter, written as ONE global summary row
(`ReasonCode = GlobalCapExceeded`, `suppressedCount`) when the window closes. Memory is bounded too: 10,000 keys, then a
shared overflow key. An authentication failure is never written on the request thread: the request enqueues on a bounded
drop-oldest background queue (capacity `Audit:BufferCapacity`; drops are counted in `audit.buffer.dropped` and warned about),
drained by one background reader and flushed at shutdown, so the chain lock is not taken for an unauthenticated request. The
Broker also answers 429 with Retry-After to a source group that fails authentication more than
`ServiceAuth:FailureRateLimitPermits` times (default 60) per `ServiceAuth:FailureRateLimitWindowSeconds` (default 60), and
does no audit or log work for those requests; only failures spend permits, so a valid token is never throttled.

**Runner**: `runner.connector.secret-delivered` (run, tenant, node, target system, scope, lease as columns; connector id and
placement as attributes; Granted when delivered, Error with a reason otherwise; **no value**). `IConnectorSecretDeliveryAudit`
(Application port, `ConnectorSecretDeliveryAudit` in Infrastructure, registered by `AddRunnerAuditing`). The call at the
delivery point is part 2's. The connection test worker (part 3) writes the same event for a probe: `RunId` NULL, `NodeId` `connection-test`,
connector id `connection:<connection id>`, and the extra attribute `connectionTestId`; the delivery audit is **required** (no record, nothing sent).

**Probe leases and the legacy table (part 3):** a probe lease has no run, so **nothing is written to `security.CredentialAuditLog`** for it (its `RunId` is a NOT NULL
foreign key); `audit.AuditEvents` (no foreign key) is the record. Revoke and reap rows of a probe lease also carry the `connectionTestId` attribute and `RunId` NULL.

**Platform secret reads** (category `secrets`): `secrets.secret.first-read`, `secrets.secret.version-changed`,
`secrets.keyset.refresh-accepted`, `secrets.keyset.refresh-refused` (ReasonCode = the fixed refusal reason, outcome Denied).
Carried by the secret **name** only. **A cached read writes nothing** (one row per use of a secret would drown the log). The
secrets seam stays free of Audit: `ISecretAuditSink` lives in `Secrets.Application`; `AgentPlatform.Audit.SecretsAdapter` adapts
it. Wired in the Broker (its key-set refresher), the Runner worker and the Platform API. **Start-up ordering:** the
connection string comes from the secrets provider, so early events are queued in a bounded in-memory buffer (`Audit:BufferCapacity`,
default 1000, drop-oldest, counted in `audit.buffer.dropped`) and a background pump writes them, retrying every
`Audit:BufferRetryDelayMs` until the first successful connection.

### `security.CredentialAuditLog` (decision)

The legacy narrow table is **kept and still written**, next to `audit.AuditEvents` (dual write). Reasons: existing readers and the
FK-bound Run history reports use it; it is the cheap, safe choice. It is **the legacy narrow view** and `build-platform-audit`
retires it. The two differ on purpose: the legacy table cannot hold a RunNotFound denial (its `RunId` is a foreign key) and has no caller
fields. A compatibility view was not built because the legacy table is *written*, not just read, by the Broker.

### Reading a Granted record that is followed by a Denied or Error record (WA-F12)

Some actions write their **Granted** record BEFORE they take a lock or change anything (a required write: if it cannot be written, nothing is applied). When the action then loses a race or is
refused under the lock, a second record follows with the SAME id attributes (for example the same `submissionId`, `testId`, `jobId` or `entryId`): **Denied** (a refusal such as
`SUBMISSION_STALE`, `MAKER_CHECKER`, `TEST_RATE_LIMITED`, `JOB_ALREADY_OPEN`) or **Error** (a failure). **A Granted record followed by a Denied or Error record under the same id means the
action was NOT applied.** The Granted record then states only that the request was accepted for processing and recorded first. To decide whether an action took effect, read the LAST record for
the id: Granted with no later Denied or Error is applied; anything else is not. This applies to `connectors.connection.approved`, `connectors.test.requested`, `connectors.discovery.requested`
(import by URL, sample request, relational Test and Discover jobs) and the retired `credentials.allowed-host.*` events (old records only).

**Not yet merged (feat/destination-simplification), 2026-11-20: credential delivery records under the binding rule.** The allowed-hosts routes are gone, so no `credentials.allowed-host.*` record is
written any more (the types stay registered for old records), and the routes' audit declarations went with them (the audit architecture test's reviewed list is unchanged). Every credential
delivery and refusal is still recorded through `IAuditWriter`, granted and denied alike: `broker.lease.granted|denied`, `broker.probe.granted|denied`, `runner.connector.secret-delivered`,
`runner.database.login-delivered` and `runner.mailbox.credential-delivered`. Their host-policy attribute (`hostPolicy`) now reads `Bound` (delivered to the approved connection's own destination)
or `Refused` with the refusal code as the reason: `NotSubmitted` (a Draft with no open submission), `DestinationMismatch` (not the revision's destination), `ScopeBoundElsewhere` (an Active
revision binds the scope to another destination), `ConnectionRequired` (a run lease that names no connection for a kind or scope that needs one), `RevisionNotUsable`, `HostInvalid`, `ScopeInvalid`
or `Unavailable` (fail closed). Records written before the change keep `Listed`, `NoListLegacyAllow`, `NoListDraft`, `NoListNotPermitted` and `HostNotListed`. A connection's approval
(`connectors.connection.approved`) is what approves its destination.

## 6a. Platform-wide audit (`build-platform-audit`)

**How a route is audited.** Every security-sensitive route declares `[Audited("event.type")]` (minimal APIs: `.Audited("event.type")`,
added before other endpoint filters); every other POST, PUT, PATCH or DELETE route declares `[NotAudited("reason")]`. The architecture
test `PlatformAuditArchitectureTests` reads the real host's endpoints and fails on an undeclared mutating route, an unaudited sensitive
GET (secret health, artifact download, audit export, LLM key views), an unregistered event type, or a change to the reviewed
`[NotAudited]` list. The pipeline (`src/Audit/AgentPlatform.Audit.AspNetCore/EndpointAudit.cs`):

1. a capture filter (global MVC action filter; minimal-API endpoint filter) marks the request as *reached* (authorization passed) and keeps
   the arguments and the result;
2. the action may add facts through `HttpContext.AuditFacts()` (created ids, a domain reason such as `MAKER_CHECKER`,
   `LAST_PROJECT_OWNER`, `PROJECT_NOT_ACCESSIBLE`); a required action calls `HttpContext.RequireAuditAsync()` before its effect;
3. `RequestAuditMiddleware` (before authentication) writes the declared event once: outcome from the final status (2xx/3xx Granted, 4xx
   Denied, 5xx Error), reason from the facts, else the problem's machine-readable `code`, else the status (`VALIDATION_FAILED`,
   `NOT_FOUND`, `CONFLICT`, ...); typed `ProjectId`, `WorkflowId`, `WorkflowVersionId`, `RunId` and the declared attributes from facts,
   route values, arguments and the result (ids, integers, flags and enum names only; text, from the route or from a fact, only when it is an
   identifier-safe token that passes the secret guard, otherwise `invalid`; a declared `...Sha256` attribute is the digest of the route
   value). Only arguments bound from the route, query, body or form are read, never injected services, headers or special parameters;
   an action can keep a typed column empty with `AuditFacts().Withhold(...)` (the CSV export does, so a filter never makes it look like a
   project or run event). The event's tenant comes from a `tenantId` fact only (set by the action after it proved something, see the
   webhook below), never from a request value. A component adapter that already wrote the declared type (connection wizard) is not
   duplicated. An unhandled exception writes the event as Error `UNHANDLED_EXCEPTION`; a `BadHttpRequestException` writes it with the
   exception's status (400: Denied `VALIDATION_FAILED`);
4. every 401 and 403 not owned by a reached audited route is written as `access.authentication.failed` / `access.authorization.denied`,
   coalesced per (source group, status, reason, route, principal) and queued off the request thread (`AuditDeferredQueue`, the
   host-neutral form of the Broker's queue; same window and drop-oldest buffer as section 6, two lanes below). Reasons: `TokenMissing`,
   `TokenInvalid`, `TokenExpired`, `WrongAudience`, `WrongIssuer`, `TokenSignatureInvalid`, `NotServiceToken`, `TenantUnresolved`,
   `PrincipalUnresolved`, `WrongPrincipalKind`, `PermissionMissing`, `Forbidden` (a 403 returned by an unaudited action). When no endpoint
   matched, the `route` attribute, the coalescing key and `CalledEndpoint` carry the fixed marker **`[unmatched]`**, never the path text
   (a path is attacker text and can hold personal data);
5. an `[Audited]` route that answers 4xx without being reached (a body or parameter that could not be bound) writes its **declared** event
   as Denied with the status reason; one that completes unreached with 2xx or 5xx (metadata without the filter) writes
   `platform.request.unaudited` and logs an Error, so a forgotten audit is visible (429 writes nothing);
6. the first authenticated user request of each token id writes `access.session.first-seen` (deferred; at most 100,000 token ids are
   remembered per process, then the set is cleared, so a token can be recorded twice).

**Anonymous callers never write on the request thread.** Every record of a caller without a validated identity (a declared record of the
webhook or the development token route, an unaudited fallback, an exception row) is queued through `AuditDeferredQueue`, keyed by source
group, event type, outcome, reason and route template, and coalesced like the 401/403 rows: a flood of 200 wrong-secret webhook calls from
one address is one row plus a summary with `suppressedCount`. A disabled development route (outside Development, no opt-in) writes nothing
at all. **Two lanes and two budgets:** the anonymous lane (`Audit:BufferCapacity`, global cap `Audit:CoalesceMaxImmediatePerWindow`) and
the authenticated lane (`Audit:AuthenticatedBufferCapacity`, default 1,000, own cap `Audit:AuthenticatedCoalesceMaxImmediatePerWindow`,
default 500) for authenticated callers' 401/403 rows, `access.session.first-seen`, `AUDIT_WRITE_FAILED` rows and a proven webhook fire. An
anonymous flood can neither evict authenticated items nor fold them into its `GlobalCapExceeded` summary.

**Accepted limits of the authenticated lane (PA-F16).** A proven webhook fire's Granted row is deferred on the authenticated lane (the caller
is still an Anonymous principal, threat T2), not written inline, so under a flood of that lane (drop-oldest at 1,000, cap 500 immediate rows
per window) it can be dropped. An authenticated caller who floods their own 401/403 rows can likewise evict other callers' queued
`access.session.first-seen` rows; the flooder stays identified in their own rows and summaries. Both are accepted; writing a proven fire
inline, or keying the authenticated lane per principal, are the options if this changes.

**Webhook tenant.** A webhook call is anonymous (the shared secret, not a token). A refused call has no tenant. Once the secret is proven,
the record carries the trigger's tenant and workflow, derived server-side from the trigger, so a tenant Admin sees the fires of their own
triggers; such a Granted record is keyed per request (separate fires are never folded together).

**Persona at the time** is resolved for user callers through `IAuditPersonaResolver` (the Platform API implements it over the identity
component). For a required action it is resolved before the effect (the record is written first). For a best-effort record it is
resolved after the action, so an action that changes the caller's own personas (a self-revoke) records the personas the caller holds
AFTERWARDS. Read such a row together with its `identity.persona.revoked` attributes (review finding PA-F11; accepted, not changed). Sign-in and token refresh happen in Keycloak; the platform records what it sees (first request of a token, `TokenExpired`
401s, and the development token routes). **Sign-out has no backend route: it is a Keycloak event (its own event log), not recorded here.**

| Category | Event types (attributes) |
|---|---|
| access | `access.authentication.failed` (method, route, suppressedCount), `access.authorization.denied` (method, route, permission, requiredKind, suppressedCount), `access.session.first-seen` (route is the template or `[unmatched]`) |
| platform | `platform.request.unaudited` (method, route, status, declaredType) |
| auth | `auth.dev-token.issued` (userId, tenantId), `auth.tenant.switched` (tenantId) (Development only) |
| projects | `projects.project.created/updated/archived/restored`, `projects.member.added` (userId, personaRoleId; **required**), `projects.member.removed` (userId) |
| identity | `identity.persona.assigned` (**required**), `identity.persona.revoked` (userId, personaRoleId), `identity.approval-settings.updated` (requireSecondPerson, the new value as a flag; section 6d) |
| llm | `llm.provider-key.set` (**required**), `llm.provider-key.deleted`, `llm.project-key.set` (**required**), `llm.project-key.deleted` (providerId only, never the value), `llm.provider-key.viewed`, `llm.project-key.viewed`, `llm.route.created` (routeKind), `llm.route.updated/deleted` (routeKind, routeKey), `llm.settings.updated` |
| secrets | `secrets.health.viewed` |
| artifacts | `artifacts.artifact.downloaded` (artifactId; **required**), `artifacts.settings.updated`, `table.preview.read` (sizeBytes, format, rowCount, columnCount, skippedCount, errorCode; the Studio preview route; Granted **required**, Denied and Error best effort), `runner.file.table-read` (artifactId, sourceKind, intakeMessageId, format, sizeBytes, rowCount, columnCount, skippedCount, truncated; the Runner's service client; Granted **required**, Denied and Error best effort; never a file, sheet or header name or a value) |
| agents | `agent.delegated` (callerAgentId, callerAgentVersionId, calleeAgentId, calleeAgentVersionId, kind, depth; tenant, project, run and node typed; the Runner's service client; written for EVERY delegated agent call, Granted when the gates passed and the callee is about to run, Denied with the refusal code as the reason: DELEGATION_CYCLE, DELEGATION_DEPTH, AGENT_INPUT_MISMATCH, BUDGET_EXHAUSTED, AGENT_KIND_NOT_AVAILABLE; a callee found not read-only at run time (DELEGATE_NOT_READ_ONLY) gets a Granted record for the admission and then a Denied record, and a host with no audit cannot delegate (the grant is written before anything runs); an admitted call that then fails gets ONE closing record with outcome Error and the real cause as the reason: BUDGET_EXHAUSTED, TIMED_OUT, CALLEE_LOGIN_REFUSED, CALLEE_ITERATION_LIMIT, AGENT_OUTPUT_MISMATCH, AGENT_REPORTED_FAILED, LLM_BUDGET_EXCEEDED, CONTEXT_LIMIT, MODEL_CALL_FAILED, TOOL_PLATFORM_FAULT, NO_RESULT; best effort, the call row in execution.RunAgentCalls is the durable record of the same call; never a prompt, input, output, secret, vault path or key id; build-agents-as-tools) |
| assets | `assets.asset.upserted` (assetId or nameSha256, isSecret, createOnly), `assets.asset.deleted` (assetId or nameSha256), `runner.asset.secret-bound` (assetId; tenant and run typed; the Runner's service client; **required**): never a value |
| runs | `runs.run.started`, `runs.run.cancelled`, `runs.run.rerun` (newRunId) |
| queues | `queues.queue.created` (queueId), `queues.item.added`, `queues.item.requeued` (queueId, itemId), `queues.item.added-by-run` (queueId, itemId, duplicate; typed node id; the Runner service principal; **required** for a new item, written inside the insert's transaction), `queues.item.add-denied` (queueId, itemId, rows; fixed reason code; rows is the requested row count of a refused bulk add), `queues.items.bulk-added-by-run` (queueId, added, skipped, rows, duplicate; typed node id; the Runner service principal; one record per bulk add step, **required** for a call that wrote or skipped rows, written inside the insert transaction; a replay is best effort; counts only, never a row, reference, batch id or field value), `queues.items.exported` (queueId, returned, columns, truncated, hasBatchFilter, filterStatus, filterCategory; the CSV export of a work queue, **required**, written before any byte of data leaves; counts and filter codes only), `queues.items.read-by-run` (queueId, count, truncated, includeContent, statusFilter, hasBatchFilter, hasDateFilter; Granted **required**, Denied best effort; never content, reference, batch id or result), `queues.item.run-started|succeeded|failed|deferred|recovered` (queueId, itemId, triggerId, attempt, willRetry, newStatus; the queue-consumer service principal; best effort, deferrals coalesced) |
| triggers | `triggers.trigger.created|updated|enabled|disabled|deleted` (triggerId, triggerType, queueId, maxConcurrency): the four mutating trigger routes declare `[Audited]` with these types and write the row themselves inside the change's transaction (Granted **required**, Denied best effort), setting `Handled` so the pipeline adds nothing; no route is `[NotAudited]` |
| intake | `intake.artifact-grant.created` (messageId, itemId, runId, triggerId; the queue-consumer service principal; **required**, written before the grant and before the run is dispatched; a Denied or Error row under the same ids follows if the grant then did not stand) |
| catalog | `catalog.agent.created/draft-saved/archived` (agentId), `catalog.agent.published` (agentVersionId), `catalog.agent.settings-updated`, `catalog.agent.delegate-added` (agentVersionId, delegateVersionId; granted, or refused with the rule's code as the reason), `catalog.agent.delegate-removed` (agentVersionId, delegateVersionId), `catalog.agent-template.used` (templateId, agentId), `catalog.tool.created/draft-saved/archived/unarchived` (toolId), `catalog.tool.published` (toolVersionId), `catalog.connector-definition.created/draft-saved/archived` (definitionId), `.version-published/version-deprecated/version-archived` (definitionVersionId), `.imported` (variant), `.import-accepted` (jobId, definitionId), `catalog.connection.created/updated` (variant, connectionId), `.draft-saved` (variant legacy, relational or data, connectionId, revisionId; the data variant of project connections part B also carries definitionVersionId, action `query-saved|query-replaced|items-added|item-removed`, key, keys, keyCount and itemCount: keys and counts only, never SQL text, parameter values or rows), `.revision-activated` (revisionId), `.draft-discarded`, `.archived` (connectionId) |
| connectors, credentials | the connection wizard's existing types (section 3) now also declare their routes |
| credentials (logins by name; **superseded by revision 3 of project connections (the table above): `stored` and `replaced` are retired and no longer written, `created` and `vault-check-requested` replace them; kept here as the record of the earlier shape**; not yet merged, feat/connections-plumbing) | `credentials.login.stored` (`POST /api/v1/credential-logins`) and `credentials.login.replaced` (`PUT /api/v1/credential-logins/{assetId}`); attributes `targetType` (Browser, Relational or Mailbox), `scopeName` (the derived scope), `activeConnectionCount` (replace only, revision cycle 1: how many connections, archived ones too, have an Active revision on the login; a count only) and `assetId` (a replace carries it; an add does not, because the asset does not exist when the **required** Granted row is written first, so an add is identified by target type and scope). **Granted** is required and written before anything is stored: no audit row, nothing stored, 503. **Denied** with a fixed reason for every refusal after authorization (`LOGIN_TYPE_NOT_SUPPORTED`, `LOGIN_INVALID`, `LOGIN_SCOPE_EXHAUSTED`, `LOGIN_STORE_NOT_CONFIGURED`, `LOGIN_RATE_LIMITED`, `LOGIN_NAME_TAKEN`, `PUBLISH_REQUIRED` (a replace of a login an Active connection uses by a caller without `connectors.publish`), `NOT_FOUND`); refused attempts beyond the per-user budget of 30 per 10 minutes are answered 429 and write **no** row (the budget's own Denied rows are the trail); a 403 from `connectors.manage` is the pipeline's own Denied row. **Error** with a fixed code after the Granted row (`SCOPE_CONFLICT`, `VAULT_WRITE_FAILED`, `SCOPE_MARK_FAILED`, `ASSET_CREATE_FAILED`, `LOGIN_NAME_TAKEN`). **Never** a username, password, connection name, login name, vault path or secret name: the event declares no such attribute, the routes bind no body parameter (the body is read by hand, 8 KiB cap), and the pipeline never reads a body. Tested in `CredentialLoginsHttpTests`. |
| workflows | `workflows.workflow.created/updated/deleted`, `workflows.version.draft-saved/restored`, `workflows.version.promoted`, `workflows.workflow.rolled-back` (environment), `workflows.trigger.webhook-fired` (triggerId, fired), `workflows.trigger.fired` (triggerId; the trigger-scheduler service principal), `workflows.chat-session.created/shared/share-revoked` (sessionId, userId) |
| approvals | `approvals.task.assigned` (taskId; the Runner's service principal), `approvals.task.resolved` (taskId, decision), `approvals.task.cancelled-for-run` (closed), `approvals.task.escalated` (taskId, recipients; system principal) |
| audit | `audit.exported` (returned, truncated, filter codes; **required**) |

`[NotAudited]` (reviewed): connector import preview (nothing stored), Workflow Studio chat (suggestions only), canvas layout (cosmetic),
and the four Studio comment routes (free text kept in the Studio's own comment trail).

**Asset identity (PA-F09).** Asset rows carry the asset **id**: an edit and a create are looked up after the write, a delete before it. Only
when no asset exists (a create refused before anything was stored) does the row carry `nameSha256`, the unsalted SHA-256 of the name. A
dictionary can reverse a low-entropy name from that digest; asset names are not secrets and tenant Admins can list them anyway, so this
remaining case is accepted.

**Reason codes added in review cycle 1.** `REQUIRED_NOT_PREWRITTEN`: a `Required` route succeeded without writing its record before the
effect (the forgotten required write): the middleware logs an Error and writes the record afterwards with this reason, so the gap is visible
in the trail. `AUDIT_WRITE_FAILED`: a required write failed (the action answered 503 and applied nothing); the middleware queues a deferred
Error row of the declared type with this reason, best effort, so the failure is in the trail once the store is back (coalesced per type and
principal).

**Replay (T10).** No audit record is written from orchestration code. `approvals.task.assigned` is written by the Platform API when the
Runner's activity calls `POST /internal/v1/approval-tasks`; if DTF retries that activity, a second row can be written for the same task
id (the route itself is idempotent per run and node). Read duplicates by `taskId`.

**Send email (`build-send-email-step`, merged 2026-11-29).** Event type `email.sent` (category email): written for every send attempt by the
Send email step and for "Send a test email to me" (test=true), granted, denied or error. The granted record is required and written before the
SMTP connection opens. It records the addresses, the recipient count and a SHA-256 of the full recipient list; never the body or attachment
content. A refused compose records only a code; a refused attachment records the valid addresses and count.

## 6b. Required versus best effort

**Required (fail closed, written before the effect; a failure answers 503 and applies nothing):** persona assignment, project membership
add and role change (`projects.member.added`), LLM provider key set or replace (tenant and project), artifact download, audit CSV
export. When such an action is then refused, a second record under the same ids follows (Denied or Error), as in WA-F12 above.
Service account permission changes have no route today (seeded by migrations only). Asset secret values are never returned by any
Platform API route (write-only). **Secret asset reads (Runner, PA-F04):** the only read of a secret value is the Runner binding a secret
Text asset into a run (`SqlAssetValueSource`, inside `ResolveAssetsActivity`, once per run before any node runs). It writes
`runner.asset.secret-bound` (tenant, run, asset id; never the value or name) for every secret asset BEFORE the value is returned; when that
write fails the lookup throws, the run ends with "Could not look up the assets" and no node receives the value. The record has no node id:
the binding is one run-level snapshot. A `Required` route that forgets its pre-effect write is recorded with `REQUIRED_NOT_PREWRITTEN`
(section 6a).
**Best effort (written after the effect; a failure is logged, counted in `audit.write.failures`, and the answer is unchanged):** every
other event and every denial.

## 6c. Legacy tables (decision: bridge by dual write)

`audit.AuditEvents` is the audit authority. `security.CredentialAuditLog` (unchanged), `artifacts.ArtifactAccessLog` (still written,
next to `artifacts.artifact.downloaded`) and `registry.PromotionHistory` (the domain history of promotions, next to
`workflows.version.promoted` and `workflows.workflow.rolled-back`) stay as domain views; no reader changes.

**ADR 0005 machines (not built).** Machines a tenant registers will be the tenant's own and tenant-visible in the audit view; the
platform's own hosts stay hidden from tenant Admins under CC-F08 (section 9).

## 6d. Self-approved marker and the approval setting (`build-simple-approvals`, owner decision 2026-12-02)

One approval per item, by any one other person. The tenant setting **"Require a second person"** (`tenancy.TenantApprovalSettings`,
default ON for every tenant, seeded by migration 0085; no row also means ON) lets a tenant Admin allow the maker to approve their own
item. **The marker:** every approval, publish or promotion that a maker gave to their own item (only possible while the setting is OFF)
is written as the NORMAL record of that action (Granted) carrying the flag attribute `selfApproved = true`. The flag is absent (not
false) on every ordinary approval. It is declared on these event types: `catalog.agent.published`, `catalog.tool.published`,
`catalog.connector-definition.version-published`, `catalog.connection.revision-activated`, `connectors.connection.approved` (the wizard's
one approval), `connectors.link.approved` (a project link request) and `workflows.version.promoted` / `workflows.workflow.rolled-back`.
How it gets there: the one approval policy marks a per-request note when its rule answers "self-approved"; the Platform API's audit
marker middleware copies it onto the request's audit facts after a successful answer (a refused or failed request is never marked); the
connection approval and the link approval write their own records and put the flag on them directly. Only a flag is recorded: no
identity beyond the caller columns every record has, no item name.

**The setting's own change.** `PUT /api/v1/tenant/approval-settings` (tenant Admin only) writes `identity.approval-settings.updated`
(category `identity`; attribute `requireSecondPerson`, the NEW value, a flag). A non-Admin attempt is a Denied record of the same type
(`FORBIDDEN`). Reading the setting is not audited.

**Connection and its first project link.** `connectors.connection.submitted` and `connectors.connection.submission-withdrawn` carry the
tied link revision id as `linkRevisionId`; `connectors.connection.approved` carries it too (and `selfApproved` when it applies). A
withdrawn or superseded submission withdraws the link revision inside the database (trigger), so the link request is closed with the
submission; its Withdrawn state is visible in `connectors.ProjectConnectionLinkRevisions`.

## 7. Retention and purge

`Audit:RetentionDays` (default **400**, minimum **30**: below 30 the host refuses to start, and the procedure refuses a cutoff
younger than 30 days whatever the caller passes). The **only** way rows leave the table is `IAuditPurgeJob` -> `audit.PurgeOldEvents`
(`WITH EXECUTE AS OWNER`, run by the `audit_purge_role`, which the application role is not a member of):

* it takes the chain lock, deletes rows older than the cutoff from the **old end of the chain only** (never beyond the first row that is
  younger; never the newest row), and records the **purge anchor** (last purged sequence and hash) in `audit.AuditPurgeAnchors`;
* in the **same transaction** the application appends its own event `audit.purged` (category `audit`: purged count, from and to
  times, anchor sequence and anchor hash, retention days);
* the verifier starts from the anchor, so the chain stays verifiable after a purge (tested);
* the hosted option `AuditPurgeHostedService` runs it every `Audit:PurgeIntervalMinutes` (default 1440) when `Audit:PurgeEnabled` is true
  (**disabled by default**). The deployment's purge login must be a member of `audit_purge_role`.

The anchor table is itself only writable by the procedure; the `audit.purged` row and the log line carry the anchor hash, so a
SIEM holds an independent copy.

## 8. Structured log and SIEM

After each successful append the writer emits **one NLog structured event** on the logger `AgentPlatform.Audit` (Information for
Granted, Warning for Denied and Error), with properties `audit.*` (the non-secret columns, the row's `audit.hash` and `audit.sequence`)
and `attr.<name>` only for attributes the catalog marks **loggable**. No attribute JSON, no value beyond that.

Each host's `nlog.config` (Broker, Platform API, Runner worker) routes the logger `AgentPlatform.Audit` to a separate **JSON-lines
file target** `logs/audit-<date>.jsonl` (`final="true"`, so audit records never reach the console or the general log). To
ship to a SIEM, point a collector at that file, or replace the `audit` target with a network target (for example NLog's
`Network` target with `JsonLayout`) for the same logger. Fields are stable; the event properties are the keys above.

### Async targets, the security file and what is lost (build-scale-baseline)

Every file target is wrapped in an NLog `AsyncWrapper` with a bounded queue (10,000), so a log call only enqueues and never waits for disk.

* **`logs/audit-<date>.jsonl`** (logger `AgentPlatform.Audit`, final): overflow action **Block**.
* **`logs/security-<date>.jsonl`** (new; JSON lines with time, level, logger, trace, span, message, exception): overflow action **Block**. It carries
  (1) the security notices from `AgentPlatform.PlatformApi.Security` and `AgentPlatform.CredentialBroker.Security` (401/403) and the fallback audit-action loggers
  (`LoggingRelationalUsageRecorder`, `LoggingBrowserSessionAudit`), and (2) **every Warn-and-above line from any `AgentPlatform.*` logger**. Part 2 is how the
  audit and security *failure* notices (audit write failed, deferred audit queue full, broker audit trail errors, the Runner's connector-secret and credential-source
  warnings) reach a Block target: they are logged under their own component categories, not under `AgentPlatform.Audit`. The rule is not final, so those lines also
  reach the general file. Because the layout is JSON, a CR or LF in a message (for example a request path) is escaped and cannot forge a second line.
* **general `file`** (everything else): overflow action **Discard**; losing operational lines in a burst is accepted. Development adds an async Discard console that
  mirrors the general file's rules only: audit records are never mirrored, security notices are mirrored in Development only.

**Block is an availability-for-integrity trade, and it is not a guarantee.** Block prevents loss from queue overflow only. A hung or very slow log volume stalls the
threads that log audit or security lines (and can delay process exit by the flush timeout); a write error or a full disk still loses the lines (NLog's internal log,
`logs/nlog-internal.log`, level Warn, file only, never the console, records the failure); a crash or `kill -9` loses queued lines (the flush runs on a graceful stop,
`ProcessExit` and an unhandled exception). Use a **local disk** for `logs/` (not a network share) and **monitor free space** on it. The audit trail of record is
`IAuditWriter` to SQL; the NLog files are the SIEM copy.

**Retention.** `maxArchiveFiles` is 400 for audit and security and 14 for the general file. NLog 6 does not enforce it when `archiveFileName`/`archiveEvery` are
combined with a `${shortdate}` file name (verified by test with real files), so the configs set neither and NLog deletes the oldest date-named files itself.
`logs/` and `nlog.config` must be ACL-restricted to the service account and operators: `nlog.config` is `autoReload`, so anyone who can write it can change what is logged.

## 9. The Admin read API

`GET /api/v1/audit/events` (a **user** route in the Platform API; never a service principal: they get 403).

* Permission `audit.read`, seeded to the Admin persona by migration 0050 (by role name, in `tenancy.Permissions` and `tenancy.RolePermissions`);
  declared as `[AuthorizeCaller(PrincipalKind.User, "audit.read")]` like every other Admin route.
* **Tenant isolation:** the tenant comes from the validated principal, never a parameter. The query always filters on that tenant id
  on the server: another tenant's rows and rows with no tenant are unreachable, whatever filters are sent.
* **Field visibility (owner decision CC-F08):** tenant Admins get the `TenantAuditEventHttpDto` projection, a separate type WITHOUT
  `CalledMachine`, `CalledProcessId`, `CalledService`, `CalledServiceVersion`, `CalledEndpoint`, `TokenId` and `CallerHostReported`
  (owner, 2026-11-20: the reported host names a platform Runner today; it returns for tenant machines under ADR 0005). The columns stay in the store and the SIEM file for platform operators (`IAuditReader`; no operator HTTP
  route exists). `TokenIssuer` and `TokenAudience` are kept (owner confirmed 2026-11-20).
* **CSV export:** `GET /api/v1/audit/events/export`, the same permission, tenant filter and filters; at most 10,000 rows, newest first
  (headers `X-Audit-Row-Cap` and `X-Audit-Truncated`); every cell quoted with doubled quotes, and a cell starting with `=`, `+`, `-`,
  `@`, tab or carriage return prefixed with `'`. The export writes `audit.exported` (row count, truncation, filter codes) **before**
  returning; if that write fails the answer is 503 with no rows. Its typed `ProjectId`, `RunId`, `WorkflowId` and `WorkflowVersionId`
  columns stay empty (the filter ids are only in `filterProjectId`, `filterUserId`, `filterRunId`); `filterCategory` and `filterEventType`
  are recorded only when they are identifier-safe tokens, otherwise as `invalid` (the same rule applies to `audit.read`). The cap is
  `Audit:ExportRowCap` (default 10,000; a test host lowers it).
* Filters: `category`, `eventType`, `from`, `to` (UTC), `clientId`, `userId`, `outcome`, `runId`, `projectId`, `principalType`
  (User, Service, Anonymous). Paging: newest first,
  `pageSize` 1 to **200** (a larger value is clamped), opaque numeric `cursor`; the response has `items` and `nextCursor`.
  Every filter is a SQL parameter.
* Reading is itself audited: `audit.read` with the number of rows returned, the filter category and event type, the reader's user id and
  persona names.
* The verifier is not exposed over HTTP (optional in the brief); resolve `IAuditVerifier` from the host's services.

## 10. Threat model notes (for the Security Architect's chunk model)

| Threat | Control |
|---|---|
| Forged caller address through `X-Forwarded-For` | Honoured only from `Audit:TrustedProxies`; otherwise ignored (tested, spoofed header recorded as NULL). |
| Forged or lying `host` claim | Stored as `CallerHostReported`, never used for a decision, optional, no verified field exists. |
| Secret in an audit row, attribute or log | Per-event-type allow-list, secret guard on every string, only loggable attributes in the log, test scans every column with secret-shaped vault values. |
| Edit or delete of rows | Hash chain with first-broken-row verifier; `UPDATE`, `DELETE`, `ALTER` denied to the application role; purge only through a governed procedure with an anchor. A privileged DBA can still rewrite history: mitigated by the external copy in the SIEM (`audit.hash`). |
| Unauthenticated flood fills the table or starves grants | Coalescing per (source group, reason, window) with no lost counts, a global cap on immediate rows, a bounded background queue off the request thread, a per-source failed-authentication rate limit, bounded memory. |
| Audit store down | Grants fail closed (no lease); denials are still returned; secrets and other background events are buffered and retried. |
| Audit used to learn about other tenants | The read API filters by the validated tenant on the server; null-tenant rows invisible; user routes refuse service principals. |
| Personal data in an append-only table | User id and persona names only; the email lives in IdentityAccess. |
| Hostile header content (log forging) | Control characters stripped and values truncated before they reach a row or the log. |
