# Platform audit

Status: built in `build-connector-credentials` part 1b (merged at `03c9da80`). It is used today on the
**credential paths only** (Credential Broker, the Runner's secret delivery, platform secret reads). `build-platform-audit`
moves the other components (approvals, publishing, membership, ...) onto the same component.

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
Registered today: Broker (`broker.*`, see section 6), Runner (`runner.connector.secret-delivered`), secrets (`secrets.*`), audit (`audit.*`), and (connection wizard part A1, Platform API) `credentials.allowed-host.added|approved|removed` and `connectors.test.requested`, and (part A2) `connectors.discovery.requested` (kind, connection, job, host only), `connectors.connection.submitted|approved|submission-withdrawn` (ids and the manifest and revision digests), `connectors.connection.tools-generated`, and from the Runner `runner.connector.fetch-completed` (kind, job, host only, bytes read, `credentialUsed`).

### The secret-shaped guard

`AuditSecretGuard` reuses the platform's existing definitions (the tool catalog's `SecretLikeContent` value rules and the
production secret guard) and the shapes of the vault chunk: JWT, PEM block header, `Bearer`/`Basic` prefix, AWS access key,
connection-string passwords and fragments (`Password=`, `Server=...;`), `password=`/`secret:`/`api_key=` assignments,
`token=`, `sig=` parameters, base64 runs of 40+ characters, hex runs of 32+, vault path prefixes (`secret/data/`, `kv/data/`,
`vault://`, `sys/leases/`, `database/creds/`, `credentials/<guid>-`), plus literal fragments from `Audit:ForbiddenFragments`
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
  and the informational version, and the listening address and path.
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
| `broker.lease.denied` | policy denied | Denied; reason = every `CredentialDenyReason` (RunNotFound included). |
| `broker.lease.failed` | issuance failed after policy | Error; BackendFailed, RecordWriteFailed, AuditWriteFailed. |
| `broker.lease.revoked` | revoke | Granted (`Revoked`, `AlreadyRevoked`) or Error (`BackendRevokeFailed`). |
| `broker.lease.revoke-denied` | unknown or foreign lease | Denied; LeaseNotFound or LeaseNotOwned (the HTTP answer is one 404). |
| `broker.lease.reaped` | the reaper closed an expired lease | Granted; system principal `system:credential-broker`. |
| `broker.probe.granted` | a run-less probe lease was issued for a claimed connection test (`POST /credentials/probe`) | Granted; lease id, granted TTL, vault **provider name**; attribute `connectionTestId`; `RunId` NULL. **Required** write: a failed write revokes the backend lease, closes the record and issues nothing. |
| `broker.probe.denied` | policy denied a probe lease | Denied; reason `ProbeNotAvailable` (unknown, foreign, unclaimed, finished, scope-less or discarded-revision test: one reason, one HTTP answer), `HostNotAllowed` (the revision's host is not on a bound scope's allowed-hosts list, or a Draft on a scope with no list; attributes `revisionState` and `hostPolicy` carry the refusal code), `ProbeLeaseOutstanding`, `ProbeCapExceeded`, `QuotaExceeded`. Carries the token's tenant and the requested test id; no scope (the request supplies none). |
| `broker.probe.failed` | probe issuance failed after policy | Error; BackendFailed, RecordWriteFailed, AuditWriteFailed. |
| `broker.auth.failed` | authentication or authorization failure | Denied; TokenMissing, TokenInvalid, TokenExpired, WrongAudience, UserToken, PermissionMissing, AccountInactive, AccountUnknown. |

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
(import by URL, sample request, relational Test and Discover jobs) and the `credentials.allowed-host.*` events.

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

## 9. The Admin read API

`GET /api/v1/audit/events` (a **user** route in the Platform API; never a service principal: they get 403).

* Permission `audit.read`, seeded to the Admin persona by migration 0050 (by role name, in `tenancy.Permissions` and `tenancy.RolePermissions`);
  declared as `[AuthorizeCaller(PrincipalKind.User, "audit.read")]` like every other Admin route.
* **Tenant isolation:** the tenant comes from the validated principal, never a parameter. The query always filters on that tenant id
  on the server: another tenant's rows and rows with no tenant are unreachable, whatever filters are sent.
* Filters: `category`, `eventType`, `from`, `to` (UTC), `clientId`, `userId`, `outcome`, `runId`. Paging: newest first,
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
