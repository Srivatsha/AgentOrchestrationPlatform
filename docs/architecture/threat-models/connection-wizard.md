# Threat model: connection wizard (`build-connection-wizard`)

<!-- File: connection-wizard.md. Design-time threat model for build-connection-wizard, written by the Security Architect (wizard) before any builder
     starts, on consultation from the Frontend Architect. Covers deliverable 7 (allowed hosts per credential scope, credentialed tests on Draft
     revisions, run-time host binding), deliverable 8 (relational wiring: Broker database-login placement, run-scoped and run-less database leases,
     authoring, connection details, security conditions S1-S3) and the outbound calls of deliverable 1 (sample-request probe, import by URL), plus
     the one-approval flow of deliverable 2. Builders code straight from sections 5 and 6; every control W-nn names the class it lives in and the test
     that proves it. Part A (wizard, plug-in contract, REST, deliverable 7) and part B (deliverable 8) can be built and reviewed in two phases.
     Supersedes CC-F02 of threat-model-connector-credentials.md (option (a), "a Draft is never probed with its credential") with host binding.
     Inherits every control of connector-framework.md (C1-C52), threat-model-connector-credentials.md (CC-01..CC-45) and relational-engine.md
     (R1-R49) and never weakens one. -->

- **Status:** final for build, 2026-11-19. Branch `feat/connection-wizard` from `master` `dac6d78f` (last migration `0052`). Any change to a control
  after build starts goes back through the Security Architect.
- **Inputs read:** `.claude/skills/build-connection-wizard/SKILL.md`; `threat-model-connector-credentials.md` (CC-26, CC-F02); `relational-engine.md`
  (6.3, 7, 9, 11-14); `connector-framework.md` (C1-C52); `docs/audit.md`; `docs/secrets.md`; `docs/platform-status.md` (Connectors, Relational,
  Broker). Code: `ConnectionTestWorker`, `DefinitionToolRuntime` (+ `.Relational`), `PinnedToolBinding`, `ProbeCredentialBrokerService`,
  `IProbeTestReader`/`EfProbeTestReader`, Broker contracts (`CredentialRequestContract`, `ProbeContracts`, `CredentialLeaseContract`),
  `CredentialDenyReason`, `CredentialBrokerPolicyOptions`, `ConnectorCredential`/`AuthPlacements` (`PLACEMENT_NOT_SUPPORTED`, `database-login`),
  `IDatabaseLoginSource`, `DatabaseLogin`, `IntegratedSecurityLoginSource`, `DatabaseTargetPolicy`, `PlatformEndpointParser`,
  `SqlServerCallSession`, `SqlServerMetadataQueries`, `RelationalManifestParser`, `AllowListStatementValidator`, `RelationalJobServices`,
  `ConnectionEngineDescriptor`, `ConnectorEgressPolicy`, `OutboundUrlAllowlistPolicy`, the engine `ConnectCallback`
  (`AgentToolkitServiceCollectionExtensions.ConnectToValidatedAddressAsync`), `ConnectionService`, `ConnectorPorts`, `SqlConnectionStore`,
  `CredentialScopeNameRule`, `AllowedCredentialScopeRecord` and migration `0029`, `assets.Assets` (0017), migrations `0045`, `0049`, `0051`, `0052`,
  `ConnectorsController`, `ConnectionsController`, `ConnectorDefinitionsController` (import routes), `ConnectorImporter`.
- **Words:** MUST / MUST NOT are requirements. "Refused" means nothing is sent to a target, no lease is issued, nothing is written except the audit
  record, and a stable code is returned. "Same not-found" as C2. "Bound scope" is defined in 5.1.4.

## 1. Scope

In scope: allowed hosts per credential scope (storage, normalisation, admin routes, audit); the shared `ICredentialHostPolicy` service (also used
by `build-browser-engine` for secure text); host binding at the Broker (probe and run leases) and in the Runner (HTTP engine, connection test,
relational login); credentialed tests of Draft revisions; the sample-request probe and import by URL; the one-approval flow (definition version
and revision generated together, activated by one second-person approval); the relational wiring of deliverable 8, including S1-S3.

Out of scope: the browser engine itself (it only calls 5.2); per-tenant network lists and the TDS egress proxy (`build-network-boundaries`, E2 of
the relational model stays open); moving non-credential components onto the audit store (`build-platform-audit`); icons (no security content beyond
"local SVG only, no remote URL", W22).

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| WA1 | Customer connector credentials (HTTP secrets, SQL logins) | Sending one to an attacker-chosen host is the main risk this chunk creates |
| WA2 | Allowed-hosts lists | They replace maker-checker as the control that lets a Draft use a credential; whoever edits them decides where secrets may go |
| WA3 | Connection revisions and generated definition versions | They direct credentials (base URL, server) and define what tools can call |
| WA4 | The approval decision | One approval now publishes a definition version AND activates a revision |
| WA5 | Sample responses, previews, imported specs | Customer data and possibly echoed secrets enter the platform |
| WA6 | The platform's own SQL Server and databases | The relational engine must never read them (S1) |
| WA7 | Audit trail of all of the above | Repudiation of a secret delivery or a host-list change |

## 3. Actors and trust boundaries

Actors as in the three inherited models, plus: a **single tenant Admin acting alone** (holds `connectors.manage`, `connectors.publish` and the new
host permission; trusted within the tenant but never alone: every path that lets a credential leave towards a new host needs a second person); a
**malicious target** (returns redirects, huge or hostile bodies, keys named like secrets, echoes the credential).

| Boundary | What crosses | New rule |
|---|---|---|
| TB-A Console to Platform API | host-list edits, wizard saves, test/sample/import requests, approvals | identity and tenant from the principal only (C1); permissions per route; requests carry ids, paths and URLs, never secrets |
| TB-B Platform API to SQL | job rows, list entries, submissions | Platform API never connects to a target or the Broker (C27, CC-45, R40) |
| TB-C Runner to Broker | lease requests | the Broker derives the destination host from the revision row it reads itself, never from the request |
| TB-D Runner to target (HTTP, TDS) | credential, request, response | destination host:port re-checked against the scope list immediately before the lease and asserted again at connect |
| TB-E Runner to Platform API (via SQL rows) | proposals, previews, result codes | metadata and type skeletons only; no values, no secret |

## 4. Threats

| # | Threat | Closed by |
|---|---|---|
| WT1 | One Admin adds `attacker.example` to a scope list, points a Draft at it and tests with the credential (CC-F02 reborn) | W5, W6 (two-person rule on additions), W8 |
| WT2 | Host-text tricks defeat the list: case, trailing dot, IDN homograph or U-label vs A-label, `127.1`/`0x7f.1`/`2130706433`, IPv4-mapped IPv6, zone ids, default vs explicit port, userinfo | W1, W2 |
| WT3 | Wildcard abuse: `*`, `*.com`, `*.example.com` matching `example.com.evil.net` or several labels | W2 |
| WT4 | Runner's word trusted: a buggy or manipulated request names a listed host while the credential goes elsewhere | W8, W9 (Broker reads host from revision), W10 (connect-time assertion) |
| WT5 | Redirect carries the credential to another host, or to the same host on another path the checker never saw | W12 (all redirects refused) |
| WT6 | Removing the last entry silently reverts the scope to "no list" (legacy allow-anywhere) | 5.1.4 binding marker, W3 |
| WT7 | Draft test used as an oracle or exfiltration channel: full response bodies with customer data, secrets echoed into previews | W13 |
| WT8 | Test floods: credential lease churn, target abuse, Broker quota exhaustion | W11 rate limits, CC-24 caps |
| WT9 | A write sent with a credential from an unreviewed Draft | W11 (GET/HEAD only), C8 |
| WT10 | Sample URL or import URL carries a pasted secret (`?api_key=`, signed S3 URL) that is stored, logged or forwarded | W15, W16 |
| WT11 | Sample request or import by URL used for SSRF (metadata address, internal host, redirect to private) | W15, W16, CC-27 connect callback |
| WT12 | Import by URL fetched by the Platform API (control plane egress) | W16 |
| WT13 | One approval: author approves via a co-editor; content changed between submit and approve; approver never sees the generated definition | W18, W19 |
| WT14 | Wizard edits a shared legacy definition and changes behaviour of other connections | W17, W20 |
| WT15 | Database login delivered to a server not on its scope list, or as a connection-string fragment, or kept beyond the call | W29-W33 |
| WT16 | Integrated security active outside Development (Runner identity shared by all tenants) | W34 |
| WT17 | Relational engine reaches the platform's own database through an alias, IP, port, `localhost`, machine name, AG replica or DNS name | W35 (S1) |
| WT18 | `read_table` declares a system catalog (`sys.objects`, `[sys ].objects`, `[ｓｙｓ].objects`, `INFORMATION_SCHEMA.TABLES`) | W36 (S2) |
| WT19 | Runaway query plans on the customer server | W37 (S3) |
| WT20 | Wizard credential picker enumerates the vault | W23 |

## 5. Decisions

### 5.1 Allowed hosts per credential scope (D7)

> **Superseded (owner decision 2026-11-20, `build-destination-simplification`, not yet merged: `feat/destination-simplification`).** The per-scope allowed-hosts lists of this
> section (storage, routes, permission, "no allowed hosts set" state) are retired: nothing reads `security.CredentialScopeAllowedHosts` or `CredentialScopeHostBindings` (the 0053 tables
> stay, unread), the routes and `credentials.hosts.manage` are removed (migration 0061). The binding rule of section 14 replaces D7. The normaliser of 5.1.2 stays in use.

#### 5.1.1 Storage (migration owned by Data Dev; provisional name `0053_Security_CredentialScopeAllowedHosts.sql`, next free number at finish)

Two tables in schema `security` (credential policy, next to `security.CredentialLeases`); the vault path and the definition hold nothing.

`security.CredentialScopeHostBindings` (one row per bound scope; its existence means "this scope has a list"):

| Column | Type | Rule |
|---|---|---|
| TenantId | UNIQUEIDENTIFIER NOT NULL | FK `tenancy.Tenants` |
| TargetType | NVARCHAR(50) NOT NULL | with ScopeName: FK `registry.AllowedCredentialScopes (TargetType, ScopeName)` |
| ScopeName | NVARCHAR(100) NOT NULL | CHECK `LEN(ScopeName) BETWEEN 1 AND 40` (CredentialScopeNameRule is enforced in code) |
| BoundAt | DATETIME2 NOT NULL | default SYSUTCDATETIME() |
| BoundBy | UNIQUEIDENTIFIER NOT NULL | FK `tenancy.Users`; the approver of the first entry |
| | | PK `(TenantId, TargetType, ScopeName)` |

`security.CredentialScopeAllowedHosts` (the entries):

| Column | Type | Rule |
|---|---|---|
| EntryId | UNIQUEIDENTIFIER NOT NULL | PK, default NEWID() |
| TenantId, TargetType, ScopeName | as above | FK `(TenantId, TargetType, ScopeName)` to the catalog FK pair; no FK to the binding (Pending entries exist before it) |
| HostPattern | NVARCHAR(253) NOT NULL | normalised form (5.1.2): A-label host, canonical IP text, or `*.` + suffix |
| Port | INT NOT NULL | CHECK 1-65535; always explicit (default ports filled in by the normaliser) |
| IsWildcard | BIT NOT NULL | CHECK `IsWildcard = CASE WHEN HostPattern LIKE '*.%' THEN 1 ELSE 0 END` |
| Status | NVARCHAR(10) NOT NULL | CHECK IN (`Pending`, `Active`) |
| AddedBy, AddedAt | UNIQUEIDENTIFIER, DATETIME2 NOT NULL | FK `tenancy.Users` |
| ApprovedBy, ApprovedAt | NULL | CHECK `(Status = 'Pending' AND ApprovedBy IS NULL AND ApprovedAt IS NULL) OR (Status = 'Active' AND ApprovedBy IS NOT NULL AND ApprovedAt IS NOT NULL AND ApprovedBy <> AddedBy)` |
| RowVersion | ROWVERSION | If-Match on approve and remove |
| | | UNIQUE `(TenantId, TargetType, ScopeName, HostPattern, Port)`; INDEX `(TenantId, TargetType, ScopeName) INCLUDE (HostPattern, Port, Status)` |

Grants: `app_role` SELECT on both; INSERT on both; UPDATE only `Status, ApprovedBy, ApprovedAt` of entries; DELETE on entries only;
**DENY DELETE and UPDATE on `CredentialScopeHostBindings` to `app_role`** (binding is monotonic; an operator may unbind by hand with a DBA login);
`runner_restrictions` and `platform_api_restrictions` patterns: DENY INSERT, UPDATE, DELETE on both tables to `runner_restrictions` (the Runner and
the Broker read only). Trigger `TR_CredentialScopeAllowedHosts_Rules`: refuse an UPDATE that changes anything but the three approval columns, refuse
`Active` to `Pending`, refuse more than 50 rows per `(TenantId, TargetType, ScopeName)`; on the first transition of a scope's entry to `Active`
insert the binding row (`BoundBy = ApprovedBy`) if absent.

#### 5.1.2 Normalisation (`AgentPlatform.CredentialHosts.Domain.CredentialHostNormalizer`, pure, no I/O, no third-party library)

One normaliser for list entries, URLs (HTTP, browser) and database servers; every comparison is ordinal on its output.

1. Reject null, empty, longer than 253 characters (before IDNA), any whitespace, control, bidi or zero-width character, and any of `/ \ ? # @ % ;
   , " ' < > [ ]` in a host name (brackets only around an IPv6 literal in URL form). `%` refuses IPv6 zone ids.
2. **From a URL** (`FromUrl(Uri)`): absolute, scheme `https` or `http` only; userinfo refused; host from `Uri.IdnHost` (so `Uri` has already turned
   IPv4 shorthand into dotted quad); port = `Uri.Port` (explicit or scheme default: https 443, http 80).
   **From a database server** (`FromServer(string server, int port)`): plain host or IP literal; a Development `host\instance` keeps the host part;
   port = the details' port (default 1433 set by the details form). IPv4 shorthand (`127.1`, `0x7f.0.0.1`, `2130706433`, octal `0177.0.0.1`,
   leading zeros) is **refused**, not interpreted.
   **From a list entry** (`FromEntry(string text, int? port, string targetType)`): host text plus optional `:port`; port missing = the target type's
   default (`HttpApi` and `Browser` 443, `Relational` 1433).
3. IP literals: IPv4 must be four decimal octets 0-255 with no leading zeros; IPv6 parsed by `IPAddress.TryParse`, no scope id, written by
   `IPAddress.ToString()` (compressed lower-case); an IPv4-mapped IPv6 address becomes its IPv4 form. IP literals are allowed in entries and match
   only an identical literal (a host name never matches an IP entry by resolution; resolution checks are the network policy's job).
4. Host names: one trailing dot removed (two refused); `System.Globalization.IdnMapping` with `UseStd3AsciiRules = true`, `AllowUnassigned = false`
   converts U-labels to A-labels (`bücher.example` to `xn--bcher-kva.example`); then `ToLowerInvariant`; the result must be ASCII, each label 1-63 of
   `[a-z0-9-]` not starting or ending with `-`, at least two labels, total at most 253. A host that fails IDNA is refused (no fallback to the raw text).
   Loopback names (`localhost` and the aliases `DatabaseTargetPolicy` lists) are accepted by the normaliser but the network policies keep refusing
   them outside Development.
5. Port: integer 1-65535. `example.com` and `example.com:443` are the same entry for HTTP; `:8443` is a different entry.
6. **Wildcard (allowed, narrow):** only for target types `HttpApi` and `Browser`, never `Relational`. Form `*.` + suffix, the suffix normalised as a
   host name with **at least two labels** whose last label is not all digits (so never an IP), no other `*` anywhere. Bare `*`, `*.com`, `a.*.com`,
   `*example.com`, `**.x.y` are refused. Matching: host `h` matches `*.s` when `h` ends with `"." + s` and the part before it is **exactly one label**
   (no dot). `*.example.com` matches `api.example.com`; not `example.com`, `a.b.example.com`, `evilexample.com` or `api.example.com.evil.net`. IP
   literals never match a wildcard. The Console shows wildcards with a warning; the approver sees the same warning.
7. Output: `CredentialHost { Name, Port, IsIpLiteral }` or a `CredentialHostPattern { Name, Port, IsWildcard }`, constructed only by the normaliser
   (private constructors), plus a fixed reason code on refusal (`HOST_INVALID`, `HOST_IDNA_FAILED`, `HOST_IP_SHORTHAND`, `HOST_WILDCARD_INVALID`,
   `PORT_INVALID`). Never echoes the input in an exception message.

#### 5.1.3 Who sets it, routes, permission, audit

- **New permission `credentials.hosts.manage`**, seeded to the Admin role only in the same migration, the way 0045 seeds `connectors.manage`
  (`tenancy.Permissions` by code, `tenancy.RolePermissions` joined by role name). No existing code fits: `assets.manage` is held by Author,
  `connectors.manage` is the maker permission whose holder must not alone decide where a secret may go.
- **Two-person rule on additions** (decision; owner confirmation asked in section 9, Q1): an added entry is `Pending` and has no effect until a
  different user with `credentials.hosts.manage` approves it. Removal takes effect at once by one person (it only narrows). Reason: hosts lists
  replace maker-checker as the control on Draft credential use; if one Admin could add a host and point a Draft at it, CC-F02 is back.
- Routes (Platform API, user principals only, tenant from the principal, foreign ids same 404, route-enumeration test covers them):
  - `GET /api/v1/credential-scopes?targetType=` - catalog scopes (`registry.AllowedCredentialScopes`) with this tenant's binding state and entries.
    Needs `connectors.manage` OR `credentials.hosts.manage`. Never calls the Broker or a vault (W23).
  - `POST /api/v1/credential-scopes/{targetType}/{scopeName}/allowed-hosts` body `{ host, port? }` -> 201 Pending entry. Needs
    `credentials.hosts.manage`. Validation: scope in the catalog and passes `CredentialScopeNameRule`; entry normalises; entry is inside the
    platform's network list for that target type (fast feedback; the network policies stay authoritative at connect): `HttpApi`/`Browser` -
    `AgentToolkit:AllowedHosts` (a wildcard needs a matching leading-dot suffix entry there) and `Connectors:AllowedPorts`; `Relational` -
    `RelationalEngine:AllowedServers` (name or IP in a listed range) and `RelationalEngine:AllowedPorts`, and never a platform endpoint; at most 50.
    Codes: `HOST_INVALID`, `HOST_NOT_ON_PLATFORM_LIST`, `SCOPE_UNKNOWN`, `HOST_LIMIT_REACHED`, `HOST_EXISTS`.
  - `POST /api/v1/credential-scopes/allowed-hosts/{entryId}/approve` with `If-Match` -> Active. Needs `credentials.hosts.manage`; caller =
    `AddedBy` -> 403 `MAKER_CHECKER`; stale -> 409. Re-validates the entry against the platform list under `UPDLOCK`.
  - `DELETE /api/v1/credential-scopes/allowed-hosts/{entryId}` with `If-Match` -> 204. Needs `credentials.hosts.manage`. The Console asks for
    confirmation (owner §23). The binding stays: a bound scope with no entries refuses every host.
  - Pending entries older than 7 days are deleted by the same route family's housekeeping (lazy on read) and audited as removed (`EXPIRED`).
- **Audit** (category `credentials`, through `IAuditWriter`, Platform API's event-type provider): `credentials.allowed-host.added`,
  `credentials.allowed-host.approved`, `credentials.allowed-host.removed`. Typed columns: TenantId, TargetType, ScopeName, Outcome, ReasonCode;
  attributes `entryId` (guid), `host` (text 253, the normalised pattern; a refused raw input is replaced by the marker the guard uses for
  caller-chosen text), `port` (int), `wildcard` (bool). Outcome Granted for an applied change, Denied with `FORBIDDEN`, `MAKER_CHECKER`, `STALE`,
  and every validation code above. **Write order:** Granted audit first (required: on failure nothing is applied, 500), then the SQL change, then
  the response; if the change then fails, a best-effort second event with Outcome Error and the same `entryId`. A crash can over-record, never
  under-record. 401/403 are audited by the gateway's existing rule.

#### 5.1.4 "No allowed hosts set" state

- A scope is **bound** when its `CredentialScopeHostBindings` row exists (created by the first approved entry). Bound + no matching Active entry =
  refuse, including a bound scope with zero entries. Removing entries never unbinds.
- An **unbound** scope keeps today's behaviour for **Active** revisions only (purposes `RunCall`, `ConnectionTest`, `Introspection`:
  `NoListLegacyAllow`, delivered and audited with `hostPolicy = NoListLegacyAllow`). Drafts never get a credential for an unbound scope. Browser
  secure text never gets one either (new capability, nothing to keep compatible).
- Warning text (Console, scope list, wizard Details step when such a scope is picked, connection detail): "No allowed hosts are set for credential
  <scope>. Active connections still receive it on any permitted host; Draft tests run without it. Ask an Admin to set allowed hosts." The scope
  list sorts unbound scopes that Active connections use to the top.

### 5.2 `ICredentialHostPolicy`: the one reusable service

> **Superseded in part (owner decision 2026-11-20, `build-destination-simplification`, not yet merged).** `ICredentialHostPolicy` stays the one reusable service and every consumer listed
> here still calls it before any lease, but its decision table (listed host, `NoListLegacyAllow`, bound scope with no entries) is replaced by the binding rule of section 14
> (`CredentialHostRules.Decide` over the revision row, `SqlRevisionBindingReader`). The connect-time host binding (W10: `CredentialBoundHost`, `BoundServer`, `LOGIN_HOST_MISMATCH`) is unchanged.

**New component** `src/CredentialHosts/AgentPlatform.CredentialHosts.{Domain,Application,Infrastructure}`, tests
`tests/AgentPlatform.CredentialHosts.Tests` (links `tests/Shared/TestDatabase.cs`). Placement keeps the graph literal: consumers' Application
projects reference only `CredentialHosts.Domain` (which references nothing); only hosts' `Program.cs` call the Infrastructure DI extension.

`AgentPlatform.CredentialHosts.Domain` (no references): the normaliser (5.1.2), value types, the pure decision function, and the consumer contract:

```csharp
namespace AgentPlatform.CredentialHosts.Domain;

public enum CredentialRevisionState { Draft = 0, Active = 1 }

public enum CredentialHostPurpose { ConnectionTest = 0, SampleRequest = 1, Introspection = 2, RunCall = 3, BrowserSecureText = 4 }

public enum CredentialHostOutcome { Refuse = 0, Allow = 1, NoListLegacyAllow = 2 }

public enum CredentialHostRefusal { None = 0, HostInvalid = 1, ScopeInvalid = 2, HostNotListed = 3, NoListDraft = 4, NoListNotPermitted = 5, ListUnavailable = 6 }

/// <summary>A normalised destination; built only by CredentialHostNormalizer.</summary>
public sealed record CredentialHost { public string Name { get; } public int Port { get; } public bool IsIpLiteral { get; } /* private ctor */ }

public sealed record CredentialHostQuery(
    Guid TenantId, string TargetType, string ScopeName, CredentialHost Host, CredentialRevisionState RevisionState, CredentialHostPurpose Purpose);

public sealed record CredentialHostDecision(CredentialHostOutcome Outcome, CredentialHostRefusal Refusal, Guid? MatchedEntryId)
{
    public bool MayDeliver => Outcome is CredentialHostOutcome.Allow or CredentialHostOutcome.NoListLegacyAllow;
    /// <summary>Stable audit reason code: HostNotListed, NoListDraft, NoListNotPermitted, ListUnavailable, HostInvalid, ScopeInvalid, or null.</summary>
    public string? ReasonCode { get; }
}

public interface ICredentialHostPolicy
{
    /// <summary>Decides whether the credential of (tenant, target type, scope) may be sent to the host. Never throws for a decision; fails closed.</summary>
    Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken);
}

public static class CredentialHostRules
{
    /// <summary>The pure decision table; list is null when the scope is unbound.</summary>
    public static CredentialHostDecision Decide(CredentialHostQuery query, CredentialHostList? list);
}
```

Decision table (`CredentialHostRules.Decide`), in order: scope name fails `CredentialScopeNameRule`-equivalent shape -> `Refuse/ScopeInvalid`;
bound -> `Allow` with the matched Active entry (exact name and port, or wildcard 5.1.2 step 6 and port), else `Refuse/HostNotListed`; unbound and
Draft -> `Refuse/NoListDraft`; unbound, Active, purpose `BrowserSecureText` -> `Refuse/NoListNotPermitted`; unbound, Active, other purposes ->
`NoListLegacyAllow`. Pending entries are never in the list passed in.

`AgentPlatform.CredentialHosts.Application` (references CredentialHosts.Domain): `CredentialHostPolicy : ICredentialHostPolicy` over the port
`ICredentialHostListReader.ReadAsync(tenantId, targetType, scopeName, ct)` (returns null = unbound, else the bound flag and Active entries; throws
on failure). Any exception -> `Refuse/ListUnavailable` (fail closed, logged by type only). **No cache** in the Broker; the Runner may reuse one
decision within one call only. Also `ICredentialHostListService` (list, add, approve, remove, 5.1.3) over `ICredentialHostListStore`.

`AgentPlatform.CredentialHosts.Infrastructure`: `SqlCredentialHostListReader` and `SqlCredentialHostListStore` (Microsoft.Data.SqlClient,
parameterised, explicit `SqlDbType`, no `AddWithValue`), `AddCredentialHostPolicy(this IServiceCollection, string connectionString)` and
`AddCredentialHostListManagement(...)` (Platform API only). Composed by the Broker, Runner and Platform API `Program.cs` with each host's own
platform connection string (from `IPlatformSecretProvider` as today).

**Where it is enforced (both Broker and Runner; defence in depth):**

| Point | Host comes from | Revision state | When |
|---|---|---|---|
| Broker, probe lease (`POST /credentials/probe`) | the claimed job's revision row read by the Broker: `ConnectionRevisions.BaseUrl` (HTTP) or `RelationalConnectionDetails.ServerName/Port` (relational job) | the revision row's Status | before issue; refusal `HostNotAllowed` (new `CredentialDenyReason`), audited `broker.probe.denied` |
| Broker, run lease (`POST /credentials`) | the request gains `ConnectionId` (and the Runner sends the pinned tool's connection); the Broker loads that connection **in the token's tenant**, takes its Active revision, requires its `(CredentialTargetType, CredentialScopeName)` to equal the requested scope (else `ConnectionScopeMismatch`), and derives the host from that revision | Active | before issue; for a bound scope a request without `ConnectionId` is denied `HostBindingRequired`; for an unbound scope without `ConnectionId` (legacy `toolkit.http` path) the old behaviour stays |
| Runner, HTTP definition call (`DefinitionToolRuntime`) | the final request URL after C31 assembly and origin check | Active | after argument validation and URL build, **before** the session/lease is opened; refusal `CREDENTIAL_HOST_NOT_ALLOWED`, nothing sent; repeated for every paging URL (C33) |
| Runner, connect callback | `SocketsHttpConnectionContext.DnsEndPoint` versus the bound host the engine put in `HttpRequestMessage.Options` (`ConnectorRequestOptions.CredentialBoundHost`) whenever a credential is attached | n/a | inside `ConnectToValidatedAddressAsync`, before DNS resolution; mismatch -> `UnauthorizedTargetException(HostBindingMismatch)`, no socket |
| Runner, connection test / sample request (`ConnectionTestWorker`) | final URL (base URL + validated request path) | revision Status | before the probe lease; refusal = test runs without the credential (5.3) |
| Runner, relational login (`BrokerDatabaseLoginSource`) | the revision's details (server, port) | Active for `RunCall`; revision Status for jobs | before the lease; the returned `DatabaseLogin` carries `BoundServer`; `SqlServerCallSession` refuses `LOGIN_HOST_MISMATCH` when the details it connects with differ |
| Browser engine (other chunk) | page top-level origin at the moment of typing (`FromUrl`) | Active | purpose `BrowserSecureText`; unbound scope refused |

Trust: the Broker never takes a host, URL or server from a request body. A compromised Runner can still name another same-tenant connection with
the same scope and a listed host (it already holds secrets in memory; residual R-W3). The Runner check binds the credential to the socket's actual
destination; the Broker check binds the issue to reviewed or listed data.

### 5.3 Credentialed test of a Draft revision

**Request** (Platform API, `ConnectionService.RequestTestAsync`, `POST /api/v1/connections/{connectionId}/tests`): body
`{ revisionId?, kind, method?, path? }` with `kind` in `reachability` (today's probe of the base URL), `testRequest`, `sampleRequest` (5.4).

1. `connectors.manage`; tenant and requester from the principal (C1); connection and revision in the tenant (same 404); revision Draft or Active.
2. `method` GET (default) or HEAD only, else 400 `TEST_METHOD_NOT_ALLOWED`. For `testRequest` the path is the one the wizard marks: either typed
   in Details ("Test request path") or the resolved path of the Review-step operation flagged as the test request (an operation with no path or
   query parameters left to fill).
3. Path rules (`TestRequestPathRule`, AgentToolkit.Application, shared with 5.4): starts with one `/`, at most 1,024 characters, C10 rules on the
   path part (no `//` start, `\`, `@`, `#`, whitespace, control, empty/`.`/`..` segment; `%` only as a valid `%XX`); optional query of at most 20
   pairs, names `^[A-Za-z0-9._~-]{1,64}$`, values at most 256 characters; refused when any query name is secret-like (`SecretLikeContent` key
   rules) or equals the manifest's credential parameter name (N1 analogue), or `SecretLikeContent.FindPaths` finds anything in the path or values.
   Code `TEST_PATH_INVALID` with no echo of the text.
4. Limits: C29 stays (one open test per connection 409, 10 per tenant per rolling minute 429) plus **10 per requesting user per rolling 10
   minutes** and **20 per connection per rolling hour** (429 `TEST_RATE_LIMITED`), counted over `connectors.ConnectionTests` by `RequestedBy` and
   `ConnectionId` (indexes added). Broker caps (one probe lease per test, 60 per tenant per hour, tenant hourly quota) stay.
5. "Allowed to use the scope": connections and scopes are **tenant-level** today (there is no project on `connectors.Connections`, and the Broker
   binds scopes to tenants). The check is therefore: `connectors.manage` in the tenant (tenant Admin), the revision's pair in
   `registry.AllowedCredentialScopes` (C23), the revision in the caller's tenant. If connections become project-scoped, this step adds
   `IProjectAccessPolicy` (section 9, Q2).
6. Advisory host decision (`ICredentialHostPolicy`, purpose `ConnectionTest`) to tell the user in advance whether the credential will be used.
7. Insert the row (ids, kind, method, path; nothing else from the body), audit `connectors.test.requested` Granted (required, before the
   response); every refusal above audited Denied with its code.

**Schema change** (`connectors.ConnectionTests`, same migration as 5.1 or the next one): add `Kind NVARCHAR(20) NOT NULL DEFAULT 'Reachability'`
CHECK IN (`Reachability`, `TestRequest`, `SampleRequest`); `RequestMethod NVARCHAR(4) NULL` CHECK IN (`GET`, `HEAD`); `RequestPath NVARCHAR(1024)
NULL`; `CredentialMode NVARCHAR(30) NULL` CHECK IN (`NotNeeded`, `Used`, `NoScope`, `HostNotAllowed`, `NoAllowedHosts`, `CredentialFailed`);
`PreviewJson NVARCHAR(2000) NULL` (ISJSON); `ProposalJson NVARCHAR(MAX) NULL` (ISJSON, at most 256 KiB); widen nothing else. `RequestPath` is set
to NULL when the row completes or expires (the Runner may UPDATE it; `platform_api_restrictions` DENY UPDATE on the result columns as 0052 does
for introspection jobs).

**Runner** (`ConnectionTestWorker.CompleteAsync`), in order:
1. Claim and reload (unchanged). Build the target: `revision.BaseUrl` + `RequestPath` through the C31 assembler and origin check (same scheme,
   host, port; path under the base path), `BaseUrlRule` re-check, method GET/HEAD; else Completed `CONNECT_FAILED` with nothing sent.
2. Manifest auth from the connection's newest non-archived definition version (validated; unreadable fails closed, as today). `auth.type = none`
   or no scope -> unauthenticated, `CredentialMode = NotNeeded`/`NoScope`.
3. Host decision on the final URL (`FromUrl`), purpose `ConnectionTest` (or `SampleRequest`), state from the revision. Refuse -> unauthenticated
   probe, `CredentialMode = HostNotAllowed` (bound) or `NoAllowedHosts` (unbound Draft), and the required delivery audit with Outcome Error and the
   decision's reason code. **The Console shows exactly: "This host is not allowed for credential <scope>; ask an Admin to allow it."** (for
   `NoAllowedHosts` followed by "No allowed hosts are set for this credential yet.").
4. Allow / `NoListLegacyAllow` (Active only) -> probe lease (the Broker re-decides from the revision row) -> required delivery audit
   (`hostPolicy` attribute) -> one request with the credential and `CredentialBoundHost` set -> revoke in `finally` (unchanged).
5. Response: **every 3xx is `REDIRECT_NOT_FOLLOWED`, same host included** (a same-host redirect can still reach a path no one reviewed); the
   `Location` header is never read into any field or log. Total budget 10 s. Reachability reads 0 bytes (drain up to 64 KiB, as C28). `TestRequest`
   and `SampleRequest` read at most 64 KiB of the body (more is cut, never buffered beyond).
6. **Preview** (`TestResponsePreview`, AgentToolkit.Application): only for `Content-Type` `application/json` or `+json`. A JSON key skeleton,
   values replaced by type tokens (`"<string>"`, `"<number>"`, `"<bool>"`, `"<null>"`, arrays as `[<first element skeleton>]` plus a count), depth
   at most 4, at most 40 keys, keys cut to 64 characters with control, bidi and zero-width characters replaced by `?`, every leased value
   (`ConnectorCredential.ScrubValues`) and `SecretLikeContent` hit removed from keys, whole preview at most 512 characters. Anything else: `{
   "contentType": "<type, 100 chars max>", "bytes": n }` only. Never a value, header, cookie or the status text.
7. Write `ResultCode`, `HttpStatus`, `ElapsedMs`, `CredentialMode`, `PreviewJson`, `ProposalJson` (5.4), `RequestPath = NULL`. Nothing else.

**Broker** (`ProbeCredentialBrokerService`, `IProbeTestReader`): the snapshot gains `Kind`, `RequestMethod`, `RevisionBaseUrl` (relational job:
server and port, 5.6.3). Grant only when: today's checks; `Kind` is one of the three; `RequestMethod` is GET or HEAD (NULL counts as GET for
`Reachability`); and the host decision on the revision's own URL is `Allow`, or `NoListLegacyAllow` with an Active revision. "Active only" becomes
"Active, or Draft whose revision host is on the bound list". New deny reason `HostNotAllowed` (audited with `revisionState` and the decision's
reason code; the caller-facing text stays the one fixed denial text). `broker.probe.granted` gains attributes `revisionState` and `hostPolicy`.

Write-method calls still need an Active connection: tests are GET/HEAD by rule, C8 keeps every manifest operation GET/HEAD, and nothing in this
chunk adds a write path.

### 5.4 Sample-request probe and import by URL (deliverable 1)

Both are Runner-only jobs. The Platform API inserts a row and later turns a metadata-only proposal into a Draft **as the requesting user** through
the existing validators (the R44 pattern); it never fetches (C27).

**Sample request** = a `ConnectionTests` row with `Kind = SampleRequest` on the connection's Draft revision (the wizard saves the Draft revision at
Details, so one exists by Discover). The pasted URL must start with the revision's base URL (same scheme, host, port, path under the base path);
the Platform API splits it into `RequestPath` and validates it by 5.3 step 3 (`SAMPLE_URL_NOT_UNDER_BASE_URL`, `TEST_PATH_INVALID`; a URL with
userinfo or a fragment is refused; a query name or value that looks like a secret is refused with "Remove credentials from the URL and pick a
credential instead"). Outbound rules are those of 5.3: C21 base-URL rules, `AgentToolkit:AllowedHosts`, `Connectors:AllowedPorts`, private and
metadata address block and the connect callback (CC-27), no redirects at all, no proxy, no cookies, no decompression, 10 s, 64 KiB read.
**Credential: yes, but only under the D7 rule** (decision): the same host decision and Broker grant as a Draft test; otherwise it runs
unauthenticated and says so (the API's own 401 then yields a proposal without a response shape).
`ProposalJson` (built by `SampleRequestProposalBuilder`, AgentToolkit.Application): `{ method: "GET", path, pathParameters[], queryParameters[],
responseSchema }` where path segments that are all digits, a UUID, or 16+ hex characters become `{p1}`, `{p2}` parameters (integer or string),
query parameters keep **names and inferred types only** (integer, number, boolean, string), and `responseSchema` is a JSON Schema of types built
from the skeleton rules of 5.3 step 6 (depth at most 5, at most 200 properties, key sanitising and scrubbing as there). No value from the URL or the
response is stored. The Platform API passes the proposal through the manifest validator (C9-C13) before it becomes part of a Draft.

**Import by URL** = new table `connectors.SpecImportJobs` (`JobId` PK, `TenantId`, `ConnectionId` NULL, `RequestedBy`, `RequestedAt`, `Format`
CHECK IN (`openapi`, `postman`), `SourceUrl NVARCHAR(2048) NULL`, `Status` Pending/Running/Completed/Failed/Expired, `ClaimedAt`, `ClaimedBy`,
`CompletedAt`, `OutcomeCode NVARCHAR(40) NULL`, `ProposalJson NVARCHAR(MAX) NULL` (ISJSON, at most 2 MiB), `SkippedJson NVARCHAR(MAX) NULL`;
identity-immutable trigger and C40 deny pattern as `RelationalIntrospectionJobs`; one open job per requesting user; claim with `UPDLOCK, READPAST`;
stale claim 2 minutes; rows deleted after 24 hours). Route `POST /api/v1/connector-definitions/import/url` (`connectors.manage`), limits 10 per user
per 10 minutes and 30 per tenant per hour.
- URL rules at the API (fast) and again in the Runner (authoritative): absolute, `https` (http only in Development and Test, CC-F11 rule), no
  userinfo, no fragment, at most 2,048 characters; refused when a query name or value is secret-like, including signed-URL markers
  (`X-Amz-Signature`, `X-Amz-Credential`, `sig`, `signature`, `token`, `code`) -> `IMPORT_URL_SIGNED` ("Signed or credentialed links are not
  accepted; upload the file instead").
- **Which list:** the platform outbound allow-list, i.e. `OutboundUrlAllowlistPolicy` over `AgentToolkit:AllowedHosts`, plus
  `Connectors:AllowedPorts`, the private/reserved address block and the engine `ConnectCallback`. Not the credential host list: **no credential is
  ever attached to an import fetch** (no Authorization, no cookies, no `CredentialBoundHost`), whatever the connection's scope.
- Fetch: the engine's named client (`AgentToolkit.HttpEngine`), GET only, redirects refused (`REDIRECT_NOT_FOLLOWED`), `AutomaticDecompression`
  off, at most 2 MiB read then `IMPORT_TOO_LARGE`, 15 s total, `Content-Type` in `application/json`, `application/yaml`, `application/x-yaml`,
  `text/yaml`, `text/x-yaml`, `application/vnd.oai.openapi`, `application/vnd.oai.openapi+json`, `text/plain` (else `IMPORT_CONTENT_TYPE`).
- The Runner parses with the existing offline `IConnectorImporter` (C14 budgets, C15 drops) in memory, writes only the importer's proposal and
  skipped list, never the raw document, and sets `SourceUrl = NULL` at completion. The Platform API then creates the Draft version as the requester
  (C4: the importer is the author).
- Logs and audit carry the host only, never the path or query.

Audit: `connectors.discovery.requested` (Platform API; kind `SampleRequest` or `ImportByUrl`, connection id, host only, outcome, reason) and
`runner.connector.fetch-completed` (Runner; kind, job or test id, host, result code, bytes read, `credentialUsed` bool).

### 5.5 One approval per connection (deliverable 2)

1. **Owned definitions.** `connectors.ConnectorDefinitions` gains `OwnerConnectionId UNIQUEIDENTIFIER NULL` (FK `(TenantId, OwnerConnectionId)` to
   `connectors.Connections`, unique filtered). The wizard creates and edits only definitions it owns; a legacy definition (NULL owner, possibly
   shared by several connections) is edited only through the Advanced/legacy routes with their own publish (409 `DEFINITION_NOT_OWNED` from the
   wizard). Existing connections and tools are untouched: tool pins name definition versions, and nothing here republishes a legacy definition.
2. **One transaction** (`ConnectionWizardService.SaveDraftAsync`): create or update the owned definition, its single Draft version, the
   connection's single Draft revision and (relational) its details row, all in one SQL transaction with the connection row locked (`UPDLOCK,
   HOLDLOCK`); manifest validator (HTTP or relational, 5.6.4) and revision validator run first; any failure rolls back everything.
3. **Contributors, not "last author".** New table `connectors.ConnectionDraftContributors (TenantId, ConnectionId, RevisionId, UserId,
   FirstSavedAt)`, PK `(RevisionId, UserId)`: every wizard or legacy save of the Draft revision, its details, or the owned definition's Draft
   version inserts the saver if absent. Who counts as author when two people edited: **everyone who saved any part**, plus the submitter.
4. **Submit** (`POST /api/v1/connections/{id}/submit`, `connectors.manage`): records `connectors.ConnectionSubmissions` (`SubmissionId`,
   `TenantId`, `ConnectionId`, `RevisionId`, `DefinitionVersionId` NULL when the definition did not change, `ManifestSha256`, `RevisionSha256`
   (SHA-256 of a canonical JSON of base URL, parameters, credential pair, cap, relational details), `SubmittedBy`, `SubmittedAt`, `Status`
   Pending/Approved/Superseded/Withdrawn, `DecidedBy`, `DecidedAt`). Any later save of the revision, details or owned version marks an open
   submission `Superseded` in the same transaction; the approver then sees "changed since submitted" and the author must resubmit.
5. **Approve** (`POST /api/v1/connections/submissions/{submissionId}/approve`, `connectors.publish`) with `If-Match` (revision row version) and
   body `{ manifestSha256, revisionSha256 }` echoing what the approver was shown. In one transaction, locks connection, then definition version,
   then revision: submission Pending, both hashes equal the recomputed ones (else 409 `SUBMISSION_STALE`), caller not in contributors and not the
   submitter (403 `MAKER_CHECKER`), validators re-run on the locked content, scope in the catalog; then publish the version (`PublishedBy` =
   approver, `ManifestSha256` computed under the lock), supersede the old Active revision, activate the new one, mark the submission Approved.
   SQL backstops: the C3/C18 triggers stay, and a new check in the revision activation trigger refuses `ActivatedBy` present in
   `ConnectionDraftContributors` for that revision; the definition trigger refuses `PublishedBy` = `AuthoredBy` as today.
6. **What the approver sees** (Console review panel, from `GET /api/v1/connections/submissions/{id}`): the generated definition as a diff against
   the owned definition's current Published version (or the whole manifest when new), including operations added and removed and their methods;
   the revision diff against the Active revision (base URL host and port, server, credential scope, parameters, cap, cost guard); the credential
   line "Credential <scope> will be sent to <host:port>: on the allowed list / not on the list / no allowed hosts set (legacy)"; the contributor
   list; the two hashes that will be echoed.
7. **Legacy routes for owned objects**: `POST .../versions/{id}/publish` refuses a definition with an owner (409 `USE_CONNECTION_APPROVAL`);
   `POST /connections/revisions/{id}/activate` refuses a revision of a connection whose definition is owned (same code). Legacy connections keep
   both routes unchanged.
8. Audit (Platform API, category `connectors`): `connectors.connection.submitted`, `connectors.connection.approved` (Granted, or Denied with
   `MAKER_CHECKER`, `SUBMISSION_STALE`, `FORBIDDEN`, `CONNECTION_INVALID`), `connectors.connection.submission-withdrawn`; attributes
   `submissionId`, `connectionId`, `revisionId`, `definitionVersionId`, `manifestSha256` (SHA-256 kind), `revisionSha256`. Write order as 5.1.3.

### 5.6 Relational wiring (deliverable 8)

#### 5.6.1 `database-login` placement and the Broker-backed login source

- Target type for relational revisions is **`Relational`** (the engine's session target type, C23 semantics; vault static name
  `credentials/<tenant>/relational/<scope>`, HashiCorp role `t<tenant>_relational_<scope>`), auth `type databaseLogin`, `placement database-login`.
  `ConnectionService` accepts target type `Relational` for Relational definitions only (today it accepts `HttpApi` only). The catalog row
  `('Relational', <scope>)` is operator data (a migration may seed `('Relational', 'db-read')` for the demo lab).
- **Material shape:** the Broker lease `secret` for a `Relational` scope MUST be exactly `{ "username": "...", "password": "..." }`. The Runner's
  source refuses anything else (a `value` field, a `connectionString` field, any extra or missing field) with `LOGIN_REFUSED` and audit reason
  `SecretShapeInvalid`; never a connection string, never `Password=` in any string. The revealed dictionary is cleared immediately after
  `DatabaseLogin.SqlPassword(username, password, credentialVersion)`; `credentialVersion` = first 16 hex of SHA-256 of the Broker lease id (never
  derived from the secret). `DatabaseLogin` gains `BoundServer` (normalised `CredentialHost`) set by the source.
- **`BrokerDatabaseLoginSource : IDatabaseLoginSource`** in `AgentPlatform.AgentRunner.Infrastructure` (it uses the Runtime Broker client and
  `ServiceCallScope`; the RelationalEngine projects stay Broker-free):
  - `RunCall`: one lease **per call** (one connection per call, R37) through `POST /credentials` with `RunId`, `TargetType Relational`, the
    pinned tool's scope (C19, from `DatabaseLoginRequest.ScopeName`), `ConnectionId`, TTL = call deadline (at most 30 s) + 60 s, the Broker clamps;
    host decision first (Active); revoke when `DatabaseLogin` is disposed (20 s budget, never fails the call; reaper and TTL are the backstop).
  - `ConnectionTest` / `Introspection`: the run-less probe lease (5.6.2).
  - Broker failure or refusal -> `LOGIN_SOURCE_UNAVAILABLE` / `LOGIN_REFUSED`; never falls through to another source (R35).
  - Required audit `runner.database.login-delivered` (Outcome Granted with `leaseId`, `purpose`, `hostPolicy`; Error with reason
    `LeaseDenied`, `LeaseFailed`, `SecretShapeInvalid`, `HostNotListed`, `NoListDraft`, `ListUnavailable`) before the login is returned; a failed
    write returns `LOGIN_REFUSED` and revokes.
- `SqlServerCallSession.OpenAsync` refuses `LOGIN_HOST_MISMATCH` when `login.BoundServer` differs from `FromServer(details.Server,
  details.Port)` (a SQL login is never used against a server it was not bound to).

#### 5.6.2 Run-less lease for relational Test and Introspection

- `connectors.RelationalIntrospectionJobs` gains `JobKind NVARCHAR(20) NOT NULL DEFAULT 'Introspection'` CHECK IN (`Test`, `Introspection`),
  `WarningCodes NVARCHAR(200) NULL`, `ElapsedMs INT NULL` (relational test results do not fit `ConnectionTests`' HTTP code CHECK). One open job of
  any kind per connection (existing index). A Runner hosted service claims both kinds (`UPDLOCK, READPAST`), ids only (R42).
- `security.CredentialLeases` gains `RelationalJobId UNIQUEIDENTIFIER NULL`; `CK_CredentialLeases_Owner` becomes "exactly one of RunId,
  ConnectionTestId, RelationalJobId"; filtered unique index `UX_CredentialLeases_OpenRelationalJob (RelationalJobId) WHERE RelationalJobId IS NOT
  NULL AND RevokedAt IS NULL`; DENY UPDATE on the column to `app_role` (0051 pattern).
- `POST /credentials/probe` body becomes `{ connectionTestId?, relationalJobId? }`, exactly one (else 400, audited). For a relational job the
  Broker reads job, revision and details itself: tenant equals the token's, job Running, revision Draft or Active, target type `Relational`, scope
  present, host decision on the details' server and port (Draft needs `Allow`). TTL `ProbeMaxTtl` (60 s, clamped), one open lease per job, counts
  toward the probe cap and tenant quota; same `ProbeNotAvailable` single denial for unknown, foreign, unclaimed or finished jobs; audit
  `broker.probe.granted/denied/failed` with attribute `relationalJobId`. The Runner revokes in `finally` when the job ends.

#### 5.6.3 Section 9 of the relational model, item by item

| §9 item | How this chunk meets it |
|---|---|
| 1 Interface | unchanged; `ScopeName` filled for `RunCall` from the pinned tool; jobs read the scope from the revision; foreign = missing (`LOGIN_REFUSED`, same text) |
| 2 Resolution by tenant and connection | tenant from run scope or job row; `RunCall` uses the tool version's pair, `CONNECTION_CHANGED` before any lease (existing check in `RelationalToolRuntime`); jobs use the revision's pair; target type `Relational`/placement `database-login` only |
| 3 Lease semantics | run lease per call recorded before return, TTL <= 90 s, revoked on dispose; run-less probe lease per job (5.6.2) |
| 4 Rotation | static: next lease gets the new password (pooling off); dynamic: each lease is a login, Vault revocation statements must KILL sessions (operator note in `docs/secrets.md`); `CredentialVersion` stamp carried |
| 5 TTL vs connection | one connection per call, opened after the lease, disposed before revoke; command timeout <= 30 s < lease TTL |
| 6 Material handling | 5.6.1 shape rule; char buffer into `DatabaseLogin`; `SqlCredential` only in the adapter; Broker response body not logged (`RemoveAllLoggers`) |
| 7 Who may call | Runner only, `svc.credentials.lease` / `.probe`; Platform API composes no login source (R40 test) |
| 8 Registration | exactly one source per host; Broker source everywhere by default; failure never falls back |
| 9 Integrated gate and removal | 5.6.5 |
| 10 Tests | W29-W34 name them, including cross-tenant same scope name, marker password in no sink (closes R45 with the `dt.History`/`dt.Payloads` search), revoke after the step, probe lease, Broker down with no fallback |

**Allowed hosts apply to `Relational` scopes too** (decision): server host and port, exact names or IP literals, no wildcard. Interaction with the
operator list (`RelationalEngine:AllowedServers`, 6.3, E2): both must pass. The operator list is the network boundary (where any Runner may connect
at all, platform-wide); the scope list is the credential boundary (where this tenant's login may go). Order at connect: `DatabaseTargetPolicy.
CheckDetails` (shape, TLS, operator list, platform endpoints by text), then the host decision (in the login source, before the lease), then one DNS
resolution and `CheckResolved` on every address, then connect by validated IP with `HostNameInCertificate`, then S1. An entry outside the operator
list is refused at save (`HOST_NOT_ON_PLATFORM_LIST`); E2 (any tenant may target any operator-listed server) is narrowed for credentials, not for
reachability.

#### 5.6.4 Authoring and connection-details API

- Relational definitions are saved and published through the API and the wizard with the relational validators (`RelationalManifestParser` +
  `AllowListStatementValidator`, R13) instead of the HTTP validator, selected by the definition's engine; engine and provider must be registered
  (C7). The Platform API references `RelationalEngine.Application` and `.Domain` only (pure), never `RelationalEngine.SqlServer` or
  `Microsoft.Data.SqlClient` through it (R40).
- `GET /api/v1/connections/{id}/revisions/{revisionId}/relational-details` (`agents.view`, R28) and `PUT
  /api/v1/connections/{id}/draft/relational-details` (`connectors.manage`, Draft only, trigger-backed R29) with `{ server, port, database,
  encryptMode, trustServerCertificate, readIntent, costGuard }`: `DatabaseTargetPolicy.CheckDetails` at save (fast feedback, operator options and
  environment), C9 secret scan, no user, password or key field exists; foreign ids same 404; a save is a contributor save (5.5).

#### 5.6.5 Integrated security outside Development

Runner composition registers `BrokerDatabaseLoginSource` by default in every environment. `IntegratedSecurityLoginSource` is registered **only**
when the environment is exactly `Development` **and** `RelationalEngine:AllowIntegratedSecurity=true` (then it replaces the Broker source; still one
source per host). Outside Development a `true` setting stops the host (existing R35 guard) and the source's per-call gate stays. Removal criteria of
§9.9 are met by this chunk once the demo lab runs through a Broker-leased SQL login (the dev-logins file loaded by `scripts/dev-services-up.ps1` carries the
lab login) and the [LAB] suite passes with the Broker source; the integrated source then remains only as an explicit local opt-in.

#### 5.6.6 S1: platform-database guard by resolved server identity

The text check on `PlatformEndpoints` stays as fast feedback. The authoritative check runs **immediately after `OpenAsync`, before the session
settings batch, the `DB_NAME()` check and any other command**, in `SqlServerCallSession` (new `PlatformIdentityGuard`, SqlServer adapter):

- Fixed, engine-authored identity query (constant, not subject to the template validator, run on both sides):
  ```sql
  SELECT CONVERT(nvarchar(128), SERVERPROPERTY('MachineName')) AS MachineName,
         CONVERT(nvarchar(128), ISNULL(SERVERPROPERTY('InstanceName'), N'MSSQLSERVER')) AS InstanceName,
         d.service_broker_guid AS DatabaseGuid, d.group_database_id AS GroupDatabaseId, DB_NAME() AS DatabaseName
  FROM sys.databases AS d WHERE d.database_id = DB_ID();
  ```
  `SERVERPROPERTY` needs no permission and a login always sees its current database's `sys.databases` row.
- **Platform fingerprint:** at Runner start (and every 10 minutes) the Runner runs the same query over every platform connection string it holds
  (`ConnectionStrings:*` after the vault overlay: the Runner database, the DTF store, the toolkit database) and keeps the set of
  `(MachineName, InstanceName)`, `DatabaseGuid`, `GroupDatabaseId` and database names. If it cannot be read, every relational connection is refused
  `PLATFORM_IDENTITY_UNAVAILABLE` until it can (fail closed).
- **Refuse `TARGET_IS_PLATFORM`** (new `RelationalErrorCodes` value; Test shows it as `SERVER_NOT_ALLOWED`, R32 generic results) when: the target's
  `DatabaseGuid` equals a platform `DatabaseGuid`; or its non-null `GroupDatabaseId` equals a platform one (Availability Group replicas); or its
  `(MachineName, InstanceName)` equals a platform pair (ordinal, case-insensitive) **outside Development**; in Development the instance match refuses
  only when `DatabaseName` is a platform database name (the demo lab shares the developer's instance). The identity query failing or returning no
  row is also a refusal (`PLATFORM_IDENTITY_CHECK_FAILED`).
- Why aliases cannot bypass it: the values come from the server after the TDS login, not from the name, IP, port, `localhost`, `.`, machine name or
  DNS answer used to reach it. A hostile customer server can only make itself look like ours (it refuses itself).
- Audit `relational.target.refused` (reason `TARGET_IS_PLATFORM`), nothing else runs, the connection is closed.

#### 5.6.7 S2: `read_table` and `describe_schema` refuse system objects

One shared rule `SystemObjectRule.IsSystemObject(string schema, string name)` in `RelationalEngine.Domain`, used by the R4 validator and by
`RelationalManifestParser.ReadObject` (readTable object and describeSchema objects) and the introspection proposal builder:
- identifiers must be printable ASCII (0x20-0x7E) with no leading or trailing space (SQL Server ignores trailing spaces and is width-insensitive:
  `[sys ]`, `[ｓｙｓ]`), else `IDENTIFIER_INVALID`;
- then, trimmed and `OrdinalIgnoreCase`: schema `sys` or `INFORMATION_SCHEMA`, or object name starting with `sys` or `spt_` -> `OBJECT_NOT_ALLOWED`
  (same semantics as R4, including its false positive on names such as `dbo.SystemSettings`; authors expose those through a view);
- runtime backstop in `SqlServerMetadataQueries.ObjectColumns`: add `AND o.object_id > 0 AND o.is_ms_shipped = 0 AND s.name NOT IN (N'sys',
  N'INFORMATION_SCHEMA')`; a declared object that is not a user table or view yields no rows, so `SCHEMA_DRIFT` and nothing is read.

#### 5.6.8 S3: query cost guard R22, on by default

- The fixed session batch (R11) appends `SET QUERY_GOVERNOR_COST_LIMIT {n};` where `n` is a typed integer, never text.
- Default `n` = `RelationalEngine:QueryCostLimit`, default **100** (estimated-cost units); the operator may lower it (1-100) and may not raise it
  above 10,000.
- Per connection: `RelationalConnectionDetails` gains `CostGuardMode NVARCHAR(10) NOT NULL DEFAULT 'Default'` CHECK IN (`Default`, `Custom`, `Off`)
  and `CostGuardLimit INT NULL` CHECK (`CostGuardMode = 'Custom' AND CostGuardLimit BETWEEN 1 AND 10000`) OR (`CostGuardMode <> 'Custom' AND
  CostGuardLimit IS NULL`). It is revision content: changing it (including `Off`) needs a new revision activated by a second person with
  `connectors.publish` (R29, C18, 5.5); the approver's diff shows it. `Off` sends `SET QUERY_GOVERNOR_COST_LIMIT 0`.
- SQL error 8649 maps to `DB_QUERY_TOO_EXPENSIVE` (R10 table), no rows returned. **Unverified:** that a read-only login may run the SET statement;
  the [LAB] test with `demolab_reader_rel` proves it. If it cannot, stop and escalate; do not drop the statement silently.

## 6. Controls

**[DB]** real SQL Server database named by `AGENTPLATFORM_TEST_DATABASE`; **[HTTP]** real loopback servers through a test-only classifier hook;
**[LAB]** the throwaway customer database of the relational model (`DemoLabErpTest_Rel`) with its read-only login. Part B numbering starts at
W29 so part A can grow without renumbering.

### Part A: wizard, plug-in contract, REST, deliverable 7

| Id | Control | Where | Test(s) |
|---|---|---|---|
| W1 | Host normalisation (5.1.2) | `CredentialHosts.Domain.CredentialHostNormalizer` | `CredentialHostNormalizerTests.CanonicalForms` (theory: `Example.COM.`, `bücher.example`, `https://[::FFFF:203.0.113.5]/`, default vs explicit port, `:8443`) and `.Refusals` (`127.1`, `0x7f.0.0.1`, `2130706433` as server, `fe80::1%eth0`, two trailing dots, 64-char label, whitespace, `user@host`, invalid IDNA) |
| W2 | Wildcard semantics, never bare `*`, never for Relational | `CredentialHostNormalizer`, `CredentialHostRules` | `CredentialHostRulesTests.WildcardMatchesExactlyOneLabel`, `.WildcardEntryRefusals` (`*`, `*.com`, `a.*.com`, `*example.com`, `*.10.0.0.1`, Relational wildcard) |
| W3 | Decision table, binding monotonic, Pending ignored, port exact; the Domain's copy of the scope-name shape equals `CredentialScopeNameRule` | `CredentialHostRules.Decide` | `CredentialHostRulesTests.DecisionTable` (every row of 5.2), `.BoundScopeWithNoEntries_RefusesAll`, `.PendingEntryNeverMatches`, `.ScopeShapeMatchesCredentialScopeNameRule` (parity theory) |
| W4 | Fail closed | `CredentialHostPolicy` | `CredentialHostPolicyTests.ReaderThrows_RefusesListUnavailable`, `.InvalidHost_RefusesHostInvalid` |
| W5 | Storage rules: FK to catalog, adder != approver, 50 limit, binding undeletable, Runner cannot write | migration 0053 (provisional), trigger | [DB] `CredentialHostSqlTests.ApproverEqualsAdder_Rejected`, `.BindingRow_CannotBeDeletedOrUpdatedByAppRole`, `.RunnerRole_CannotWrite`, `.UnknownScope_FkError`, `.FirstApproval_CreatesBinding` |
| W6 | Admin routes, permission `credentials.hosts.manage`, two-person additions, same 404, platform-list check | `CredentialScopesController` (WebApiGateway), `CredentialHostListService` | [DB] `CredentialScopesHttpTests.NonAdminPersonas_Are403`, `.ServicePrincipal_Refused`, `.ForeignTenantEntry_Is404`, `.Add_IsPending_SecondAdminApproves`, `.Adder_CannotApprove_MakerChecker`, `.Remove_IsImmediate_ScopeStaysBound`, `.HostOffPlatformList_Refused`, `.StaleIfMatch_409`; route-enumeration test |
| W7 | List changes audited, audit before change | `CredentialHostListService` + event provider | [DB] `CredentialScopesHttpTests.EveryChangeAndRefusal_IsAudited`, `.AuditWriteFailure_AppliesNothing` |
| W8 | Broker probe: Draft only on a bound, listed host; host from the revision row | `ProbeCredentialBrokerService`, `EfProbeTestReader` | `BrokerProbeHostBindingTests.DraftOnListedHost_Granted`, `.DraftOnUnlistedHost_Denied`, `.DraftOnUnboundScope_Denied`, `.ActiveOnUnboundScope_GrantedLegacy_Audited`, `.ActiveOnUnlistedHostOfBoundScope_Denied`, `.HostFromRevisionRow_RequestIgnored`, `.NonGetMethod_Denied`; existing `NonActiveRevision_IsDenied_AndNothingIsIssued` rewritten as `DraftWithoutListedHost_IsDenied` |
| W9 | Broker run lease: `ConnectionId`, scope match, host decision | `CredentialBrokerService`/`PolicyEvaluatorService`, new connection reader | `BrokerRunLeaseHostBindingTests.BoundScope_WithoutConnection_Denied`, `.RevisionScopeMismatch_Denied`, `.ActiveHostNotListed_Denied`, `.ForeignTenantConnection_DeniedAsNotFound`, `.UnboundScope_NoConnection_LegacyAllowed` |
| W10 | Runner: decision before lease, every page, connect-time assertion | `DefinitionToolRuntime`, `HttpDefinitionEngine`, `ConnectToValidatedAddressAsync` | [DB][HTTP] `ConnectorHostBindingRuntimeTests.CredentialNeverReachesUnlistedHost` (no lease requested, loopback saw no credential), `.LegacyUnbound_Active_Delivers_WithHostPolicyAudit`, `.PagingNextLink_NeverCarriesCredentialElsewhere`; `SsrfConnectCallbackTests.BoundHostMismatch_NoSocket` |
| W11 | Test request validation and limits | `ConnectionService.RequestTestAsync`, `TestRequestPathRule` | [DB] `ConnectionTestRequestTests.OnlyGetOrHead`, `.PathRules` (theory), `.SecretLikeQuery_Refused`, `.CredentialParameterName_Refused`, `.PerUserLimit_429`, `.PerConnectionLimit_429`, existing C29 tests |
| W12 | Draft credentialed test end to end; all redirects refused | `ConnectionTestWorker` | [DB][HTTP] `DraftCredentialedTestTests.ListedHost_SendsCredential`, `.UnlistedHost_NoCredential_PlainMessage`, `.UnboundScope_NoCredential`, `.SameHostRedirect_NotFollowed`, `.OtherHostRedirect_NotFollowed_SecondServerSawNothing`, `.NothingSecretInRowLogsOrAudit`; existing `ConnectionTestCredentialTests.DraftRevision_IsProbedWithoutACredential` kept as the unbound-scope case |
| W13 | Preview is a type skeleton, bounded, scrubbed | `TestResponsePreview` | `TestResponsePreviewTests.NoValueEverAppears` (markers), `.KeysCutAndScrubbed`, `.AtMost512`, `.NonJson_TypeAndLengthOnly`, `.ReadsAtMost64KiB` |
| W14 | Every attempt audited, allowed and refused | Platform API, Broker, Runner | [DB][HTTP] `DraftCredentialedTestTests.EveryAttempt_IsAudited` (request, probe, delivery; reason codes; marker secret, token, vault path and key id absent) |
| W15 | Sample request: under base URL, outbound rules, proposal only, credential only under D7 | `ConnectionService`, `ConnectionTestWorker`, `SampleRequestProposalBuilder` | [DB][HTTP] `SampleRequestTests.UrlNotUnderBaseUrl_Refused`, `.SecretInUrl_Refused`, `.PrivateAddress_Refused`, `.HostOffList_Refused`, `.Redirect_Refused`, `.ProposalHoldsNoValues`, `.RequestPathClearedOnCompletion`, `.CredentialOnlyOnListedHost` |
| W16 | Import by URL: Runner only, outbound allow-list, no credential, no raw storage | `SpecImportJobs`, Runner `SpecImportWorker`, importer | [DB][HTTP] `SpecImportByUrlTests.PlatformApiNeverFetches`, `.HostOffList_Refused`, `.PrivateAddress_Refused`, `.Redirect_Refused`, `.TooLarge_Refused`, `.WrongContentType_Refused`, `.SignedUrl_Refused`, `.NoCredentialHeaderEver`, `.DraftCreatedAsRequester`, `.SourceUrlCleared`; `PlatformApiArchitectureTests.NoDataSourceEgress` still passes |
| W17 | One transaction; owned definitions only | `ConnectionWizardService` | [DB] `ConnectionWizardTransactionTests.CreatesDefinitionVersionRevisionTogether`, `.FailureLeavesNothing`, `.LegacyDefinition_NotOwned_409`, `.UnregisteredEngine_Refused` |
| W18 | One approval: contributors and submitter refused, hashes, stale, atomic, SQL backstop, legacy routes refuse owned objects | `ConnectionApprovalService`, triggers | [DB] `ConnectionApprovalTests.Submitter_Refused`, `.CoEditor_Refused` (A saves, B saves, A approves), `.SecondPerson_PublishesAndActivatesAtomically`, `.ChangedAfterSubmit_Superseded`, `.StaleHash_409`, `.TriggerRefusesContributorActivation`, `.OwnedDefinition_PublishRoute_409`, `.EveryDecision_IsAudited` |
| W19 | Approver sees the generated definition diff and the credential line | submission read model, Console review panel | [DB] `ConnectionApprovalTests.SubmissionView_HasDiffHostAndContributors`; vitest `ApprovalReview.showsGeneratedDefinitionDiff`, `.showsCredentialHostLine` |
| W20 | Existing definition-based connections and tools unaffected | legacy routes | `LegacyConnectionCompatibilityTests` (activate via old route, tool runs); full AgentRunner suite |
| W21 | Engine plug-in contract declares no secret fields | `IConnectionEngineDescriptor` registration | `EngineDescriptorContractTests.FormSchemasDeclareNoSecretFields` (C22 rule over every registered schema) |
| W22 | Console: exact plain message, decorative local icons | Console | vitest `DraftTestResult.showsHostNotAllowedMessage` (exact text of 5.3), `TypeIcons.areLocalAndDecorative` (no `http` in any icon source, `aria-hidden`) |
| W23 | Credential picker lists catalog scopes, never the vault | `CredentialScopesController` | [DB] `CredentialScopesHttpTests.Picker_ListsCatalogScopes`; Secrets `ArchitectureTests` Broker tests still pass |

### Part B: deliverable 8 (relational wiring)

| Id | Control | Where | Test(s) |
|---|---|---|---|
| W29 | `database-login` material is exactly username and password | `BrokerDatabaseLoginSource` | `BrokerDatabaseLoginSourceTests.SecretShape_OtherThanUsernamePassword_Refused` (value, connectionString, extra, missing) |
| W30 | Run lease per call: run tenant, pinned scope, ConnectionId, TTL <= 90 s, revoke on dispose, no fallback, cross-tenant refused | `BrokerDatabaseLoginSource` | `BrokerDatabaseLoginSourceTests.RunCall_LeasePerCall_RevokedOnDispose`, `.CrossTenantSameScopeName_Refused`, `.BrokerDown_LoginSourceUnavailable_NoFallback` |
| W31 | Run-less probe lease for relational jobs | Broker probe route, 0054 (provisional) lease column | `BrokerProbeLeaseTests.RelationalJob_Granted_TtlProbeMax`, `.RelationalJob_OneOpenLease`, `.RelationalJob_ForeignOrUnknown_DeniedIdentically`, `.RelationalJob_DraftNeedsListedServer`, `.BothIdsOrNeither_400` |
| W32 | Host binding for database logins, bound server asserted at open | login source, `SqlServerCallSession` | [LAB] `RelationalHostBindingTests.ServerNotListed_NoLease`, `.BoundServerMismatch_Refused` |
| W33 | Marker password in no sink; closes R45 | adapter, Runner | [LAB][DB] `RelationalBrokerLoginLabTests.LeasedPasswordAuthenticates_MarkerNowhere` (NLog, activities, audit rows, `dt.History`, `dt.Payloads`, step details), `SqlServerConnectionBuilderTests.PasswordNeverInConnectionString` |
| W34 | Integrated source only with Development opt-in | Runner composition | `RelationalArchitectureTests.RunnerComposesBrokerSource_ByDefault`, `.IntegratedOnlyInDevelopmentWithOptIn`, existing R35 tests |
| W35 | S1 identity guard | `PlatformIdentityGuard`, `SqlServerCallSession` | `PlatformIdentityGuardTests.Comparer` (theory: same guid, same AG group, same instance outside and inside Development); [LAB] `PlatformDatabaseGuardLiveTests.AliasesOfThePlatformDatabase_Refused` (`localhost\SRI`, `127.0.0.1\SRI`, machine name `\SRI`, against the platform test database), `.OtherDatabaseOnSameInstance_AllowedInDevelopment`, `.IdentityQueryFails_Refused`, `.FingerprintUnavailable_RefusesAll` |
| W36 | S2 system objects refused in readTable and describeSchema, runtime backstop | `SystemObjectRule`, parser, `ObjectColumns` | `RelationalManifestParserTests.ReadTableRefusesSystemObjects` (theory: `sys.objects`, `SYS.tables`, `[sys ]`, `sys ` with trailing space, fullwidth `ｓｙｓ`, `INFORMATION_SCHEMA.TABLES`, `dbo.sysobjects`, `dbo.spt_values`); [LAB] `ReadTableTests.SystemObjectNeverRead` (parser bypassed by test seam: `SCHEMA_DRIFT`, nothing read) |
| W37 | S3 cost guard on by default, Off only via activated revision | session batch, details, error map | [LAB] `SessionSettingsTests.CostLimitSetByDefault`, `.CostLimitRefusesCrossJoin` (`DB_QUERY_TOO_EXPENSIVE`, no request left); [DB] `RelationalConnectionDetailsTests.CostGuardOff_NeedsSecondPerson`; `SqlServerErrorMapperTests.Maps8649` |
| W38 | Relational authoring through the API uses the relational validators; Platform API never connects | `ConnectorDefinitionService`, Platform API composition | [DB] `RelationalAuthoringHttpTests.SaveAndPublish_RunValidators`, `.WriteTemplate_Refused`; `RelationalArchitectureTests.PlatformApiHasNoRelationalProvider` (extended for the new references) |
| W39 | Connection-details API | `ConnectionsController`, details store | [DB] `RelationalConnectionDetailsHttpTests.ManageOnly_DraftOnly_PolicyChecked_NoSecrets_Foreign404` |
| W40 | Relational Test and Discover from the wizard are Runner jobs with ids only, audited | Runner job service, 0054 job kind | [DB] `RelationalJobTests.RowsCarryIdsOnly` (extended for `Test`), `.TestAndDiscover_Audited` |

## 7. Audit actions added by this chunk (all through `IAuditWriter`; never a secret, token, vault path, key id, URL path or query)

| Action | Host | Category | When / outcome | Typed columns and attributes |
|---|---|---|---|---|
| `credentials.allowed-host.added` | Platform API | credentials | entry added (Granted) or refused (Denied) | TenantId, TargetType, ScopeName; `entryId`, `host`, `port`, `wildcard` |
| `credentials.allowed-host.approved` | Platform API | credentials | approved, or Denied `MAKER_CHECKER`/`STALE`/`FORBIDDEN` | same |
| `credentials.allowed-host.removed` | Platform API | credentials | removed (incl. `EXPIRED` pending) | same |
| `connectors.test.requested` | Platform API | connectors | test/sample request accepted or refused | TenantId; `connectionId`, `revisionId`, `testId`, `kind`, `revisionState`, `expectedCredentialMode` |
| `connectors.discovery.requested` | Platform API | connectors | import-by-URL or sample accepted/refused | TenantId, TargetSystem (host only); `kind`, `connectionId`, `jobId` |
| `connectors.connection.submitted` / `.approved` / `.submission-withdrawn` | Platform API | connectors | 5.5 | TenantId; `submissionId`, `connectionId`, `revisionId`, `definitionVersionId`, `manifestSha256`, `revisionSha256` |
| `broker.probe.granted` / `.denied` (extended) | Broker | credentials | new reason `HostNotAllowed`; attributes `revisionState`, `hostPolicy`, `relationalJobId` | as today plus the attributes |
| `broker.lease.denied` (extended) | Broker | credentials | new reasons `HostNotAllowed`, `HostBindingRequired`, `ConnectionScopeMismatch` | as today plus `connectionId` |
| `runner.connector.secret-delivered` (extended) | Runner | credentials | also when a credential is withheld for host reasons (Outcome Error, reason `HostNotListed`/`NoListDraft`/`ListUnavailable`/`HostBindingMismatch`) | as today plus `hostPolicy`, `host` |
| `runner.connector.fetch-completed` | Runner | connectors | sample request or import fetch finished | TenantId, TargetSystem (host); `kind`, `jobId`, `resultCode`, `bytes`, `credentialUsed` |
| `runner.database.login-delivered` | Runner | credentials | relational login leased and handed to the engine, or refused | TenantId, RunId, ScopeName, LeaseId; `connectionId`, `purpose`, `hostPolicy`, `relationalJobId` |
| `relational.target.refused` | Runner | relational | target policy, `TARGET_IS_PLATFORM`, `LOGIN_HOST_MISMATCH` | TenantId; `connectionId`, `revisionId`, `code` (never an address) |
| `relational.connection.tested`, `relational.introspection.completed` | Runner | relational | section 10 of the relational model, now through `IAuditWriter` | as that section |

Event types are registered by each host's `IAuditEventTypeProvider`; grants (deliveries, list changes, approvals) treat a failed audit write as a
failed action; denials are still returned.

## 8. Residual risks

- R-W1: an approved host can itself be malicious or compromised (the list says where a secret may go, not that the destination is honest).
- R-W2: wildcards trust every label under the suffix; shown with a warning, approved by a second person.
- R-W3: a compromised Runner can request a lease for another same-tenant connection with the same scope and a listed host (CC-F15 class). **Superseded 2026-11-20 (section 14):** with no list, a compromised Runner can request a lease for any same-tenant connection that uses the scope, and the Broker issues it only for that connection's approved destination; the class is unchanged (CC-F15).
- R-W4: unbound HTTP scopes keep the legacy behaviour for Active revisions until an Admin binds them; the warning and the sort order push that. A Relational scope with no list delivers to nobody (WB-F02), so this residual risk does not apply to SQL logins.
- R-W5: the type skeleton still reveals response structure (key names) of customer APIs to tenant Admins who already hold `connectors.manage`.
- R-W6: relational leases per call can exhaust a small tenant hourly quota under heavy agent loops (fails closed with `QuotaExceeded`).
- R-W7: the S2 prefix rule refuses user objects named `sys*` (same as R4).
- R-W8: the cost guard is an estimate; parameter-sensitive plans can still run long, bounded by R20-R23.
- R-W9 (WB-F06): S1's fingerprint covers only the Runner's own `ConnectionStrings:*` (and, outside Development, every database on the same instance as one of them). A platform database on another instance that the Runner holds no connection string for (for example a split Broker, Keycloak or audit database) is protected only by the operator list `RelationalEngine:AllowedServers` and `PlatformEndpoints`. An operator list of extra platform databases (for example `RelationalEngine:PlatformConnectionStrings`, vault-served) added to the fingerprint is NOT built; until then operators must keep such servers off `AllowedServers`. Accepted for part B. **Amended 2026-11-20 (section 14):** `AllowedServers` is retired; such a database is now protected by `RelationalEngine:PlatformEndpoints` (which can only add protection) and by the second-person approval of any connection that names it.

## 9. Open questions for the owner (spec level only)

- **Q1. Two-person rule on allowed-host additions.** The brief says only an Admin with the credential-management permission sets the list. This
  model adds that a second such person must approve each addition (removal stays one person), because otherwise one Admin can add a host and test a
  Draft against it, which is the single-person bypass CC-F02 was raised for. Owner to confirm.
- **Q2. "Allowed to use the scope in that project".** Connections and credential scopes are tenant-level today; there is no project on a
  connection, so the check is tenant Admin plus the platform scope catalog. If connections or scopes should become project-scoped, that is a spec
  change (and a project dimension on `security.CredentialScopeHostBindings`).
- **Q3. Unbound scopes and browser secure text.** This model refuses secure text for a scope with no list (no legacy to keep). This tightens the
  browser brief's interim "start host" rule once the list exists. Owner to confirm, since it means an Admin pair must set a list before any
  browser login works.

## 10. Sign-off conditions

The Security Engineer and Security Architect sign off part A when W1-W23 have their named tests present and passing on `AgentPlatformWizard`,
the inherited CC- and C-controls they touch still pass (CC-22..CC-27, CC-31, CC-35, C2, C4, C8, C18, C21, C27-C29, C31, C33), the full AgentRunner
suite and the Broker, Audit, WebApiGateway, AgentCatalog, AgentToolkit and CredentialHosts suites pass, and Q1-Q3 are recorded in the ledger with
the owner's answer or as open. Part B adds W29-W40, every R-control of the relational model the wiring touches (R10, R12, R13, R30-R40, R42-R47),
the RelationalEngine suite and the [LAB] proof with a Broker-leased login, and drops the throwaway lab database and logins at the end.

## 11. Part A security review (Security Engineer, 2026-11-19)

Scope: commits `175a5e6e..84f2d4ab` on `feat/connection-wizard` (server, migrations 0053 and 0054, Broker, Runner, Console). Method: code read of every
file named in the brief, targeted suites on `AgentPlatformWizard` (results below), and one throwaway probe test (written, run, deleted, never committed)
that confirmed WA-F01.

### 11.1 Findings

| Id | Severity | Blocking | Finding (file:line) | Fix | OWASP |
|---|---|---|---|---|---|
| WA-F01 | High | **yes** | **Whoever INSERTS the owned Draft definition version is never recorded as a contributor, so they can approve their own content.** `TR_ConnectorDefinitionVersions_Wizard` (`0054_Connectors_ConnectionWizard.sql:182-205`) is `AFTER UPDATE` only, and it records a contributor only when the owner connection already has a Draft revision (the `INNER JOIN connectors.ConnectionRevisions r ... r.Status = N'Draft'` at line 195). The legacy draft write still accepts owned definitions and INSERTs a new Draft version when none exists (`SqlConnectorDefinitionStore.cs:136-143`, reached from `ConnectorDefinitionService.SaveDraftAsync` line 154, `ImportManifestAsync` line 292, and `SpecImportService.AcceptAsync` line 146 with a `DefinitionId`). No owner check exists on any of these (only publish and activate refuse owned objects). Scenario, confirmed by the probe on the real stores and triggers: connection live, no Drafts; B (Admin: `connectors.manage` and `connectors.publish`) saves new manifest content through `PUT /connector-definitions/{id}/draft` (INSERT, AuthoredBy = B, no contributor row); A opens the Advanced tab and saves the same text (UPDATE, AuthoredBy = A, still no contributor row because there is no Draft revision yet); A edits the revision and submits; B approves: B is not the submitter, not in `ConnectionDraftContributors`, and not `AuthoredBy`, so the service check, trigger 50494 and the 0045 author trigger all pass, and B's own manifest is published by B. This breaks §5.5 point 3 ("everyone who saved any part") and W18. | Record a contribution on **every** write of an owned definition's Draft version, INSERT and UPDATE, whether or not a Draft revision exists. For example, add `DefinitionVersionId` to the contributor key, or add a `connectors.DefinitionDraftContributors (DefinitionVersionId, UserId)` table filled by an `AFTER INSERT, UPDATE` trigger. Then make the approval check, trigger 50494 and the activation backstop 50495 refuse anyone who contributed to the submitted revision **or** to the submitted `DefinitionVersionId`. Alternatively (or as well), refuse legacy draft saves, file imports and import-by-URL accepts into an owned definition with 409 `USE_CONNECTION_WIZARD`, so the only writers are paths that record. Add `ConnectionApprovalTests.InsertedDraftVersionAuthor_Refused` (the scenario above) and `.DraftVersionEditWithoutDraftRevision_Recorded`. | A01, A04 |
| WA-F02 | Medium | no (spec escalation, Q4) | Unbound scope plus Active revision plus kind `TestRequest` or `SampleRequest` gets `NoListLegacyAllow` (`CredentialHostRules.cs:118-125`; Broker `ProbeCredentialBrokerService.cs:115-123`). These kinds are new in this chunk (a GET of any path under the base URL with the live credential, plus a key skeleton), so there is no legacy behaviour to keep. The same reasoning made the model refuse unbound scopes for `BrowserSecureText` (Q3). | Owner decision: treat purposes `SampleRequest` and `ConnectionTest` with kind other than `Reachability` like `BrowserSecureText` (unbound means refused, and the test runs unauthenticated with `NoAllowedHosts`). The Broker decides from the row's `Kind`, so this is one more row in `Decide` plus the purpose mapping. | A01, A04 |
| WA-F03 | Low | no | Binding lookups depend on a case-insensitive column collation. `SqlCredentialHostListReader.cs:41-47` compares `TargetType`/`ScopeName` with `=`, while the Broker's vault path lower-cases both (`StoreBackedSecretBackend.cs:143-153`). On today's `SQL_Latin1_General_CP1_CI_AS` columns, `httpapi`/`Billing` variants find the bound row. A case-sensitive collation (a different deployment default) would read the variant as Unbound, so the same secret goes out under `NoListLegacyAllow` for Active. | Store and query the lower-cased pair (or `COLLATE Latin1_General_CI_AS` explicitly in the reader and the trigger), and add a test that a case variant of a bound pair is refused. | A01 |
| WA-F04 | Low | no | Lazy expiry deletes by id with no status guard. `CredentialHostListService.cs:253-256` calls `DeleteAsync(tenant, id, null)`, and that SQL (`SqlCredentialHostListStore.cs:216-217`) has no `Status = N'Pending'` condition. An entry approved between `FindExpiredPendingAsync` and the delete is removed and audited `EXPIRED` against the user who happened to list. Fail-safe (it narrows), but the audit trail is wrong. | Delete with `AND Status = N'Pending' AND AddedAt < @Cutoff`, and audit only the rows actually deleted. | A09 |
| WA-F05 | Low | no | The test-request path skips validation when the schema cannot be read. `ConnectionService.cs:293` validates only `if (detail is not null && schema is not null && ...)`, so with no readable definition version the path is stored unchecked. The Runner re-checks the shape (`ConnectionTestWorker.cs:241`) but not the credential-parameter-name rule (N1 analogue). | Fail closed: refuse `TEST_PATH_INVALID` (or not found) when `detail` or `schema` is null. | A03, A04 |
| WA-F06 | Low | no | Sample-request refusals write `connectors.test.requested` Denied but no `connectors.discovery.requested` Denied (`ConnectionService.cs:331-343`). §7 lists that action for refusals too. | Write the discovery Denied event for kind `SampleRequest` refusals (host only). | A09 |
| WA-F07 | Low | no | Signed-link detection covers the query only (`ImportUrlRule.cs:112-140`). A token in the path (`/download/<token>/spec.json`, pre-signed path styles) passes, and the URL sits in `SpecImportJobs.SourceUrl` until the job finishes or expires (at most 5 minutes). No credential is ever attached, so the risk is limited to the user's own token being stored briefly. | Run `SecretLikeContent` over the path segments as well, and refuse with `IMPORT_URL_SIGNED`. | A02 |
| WA-F08 | Low | no (accepted deviation, follow-up) | A file import in the wizard creates a stray unowned Draft definition (`ImportSpecPanel.tsx:104-105`, key `wizard_import_xxxxxxxx`). It is a legacy definition that a second person could later publish out of context, and it clutters the list. | Follow-up: a preview-only import route (parse and validate, return the proposal, store nothing), as import by URL already does. | A04 |
| WA-F09 | Info | no | The Platform API inserts the test or import row before writing its required Granted audit (`ConnectionService.cs:348` then `364`, `SpecImportService.cs:101` then `111`); on failure the row is deleted. A crash between the two leaves an unaudited Pending row. The Runner still writes its own required delivery audit before any credentialed send, so no credential use goes unaudited. | Optional: write the Granted record first with the pre-generated id, as `CredentialHostListService` does. | A09 |

### 11.2 Builder-declared deviations

| Deviation | Verdict | Reason |
|---|---|---|
| Gateway route-policy 403s not audited | Accepted | This is a platform-wide gap owned by `build-platform-audit` (`docs/platform-status.md:406`). The services audit every refusal they produce themselves. The picker's in-action 403 (`CredentialScopesController.RequireEitherAsync`) falls in the same class. |
| Picker GET authenticated-only with an in-action OR check | Accepted | The server-side check runs before any read; it calls neither the Broker nor a vault (W23). |
| `localhost` and single-label hosts accepted for Relational | Accepted | Only the normaliser accepts them. The network policies refuse them outside Development, and the S1 guard is part B. |
| Malformed scope names read as Unbound | Accepted | `EvaluateAsync` refuses them (`ScopeInvalid`) for every host decision. The only Unbound path is the no-ConnectionId run lease, where the vault segment rule (`StoreBackedSecretBackend.Segment`) refuses issue, so nothing is delivered. |
| Draft tools only after approval | Accepted | Stricter than the brief. Project access is checked with `CallerProjectAccess` (same 404) before generation. |
| Contributors recorded by triggers | Accepted in principle, **incomplete**: see WA-F01. | |
| Withdraw only by the submitter or a tenant Admin | Fixed 2026-11-25 (owner decision SE-D02 (a)) | Another maker gets 403 MAKER_CHECKER, audited Denied (`ConnectionApprovalTests.Withdraw_OnlySubmitterOrTenantAdmin`). Still open: Audited (Granted first). Under the destination-binding earliest-claim rule (section 14) it no longer only narrows: on a scope never approved, withdrawing or saving another maker’s earliest Draft makes a later claim the earliest. See section 14, SE-D12. |
| Private-literal import URL refused as `IMPORT_URL_INVALID` | Accepted | Fixed text with no echo, and the Runner re-checks (connect callback). |
| Stray Draft definition from the Console file import | Accepted with follow-up | WA-F08. |

### 11.3 Properties verified (no finding)

- **Credential to a host off its list:** the Broker probe and run-lease decide on the revision row (base URL or relational details) and never on the request. The Runner decides on the final URL before any lease, again for every page, and the connect callback compares the socket destination (name and port) with the bound host before DNS. Every 3xx is refused in the probe and the import, and the engine client disables redirects, proxy and decompression. IDNA, trailing-dot, IPv4 shorthand, zone id, mapped IPv6 and port variants either normalise to the same text or are refused, and a mismatch at connect fails closed. Paging next links pass the per-page guard. Import fetches attach no credential at all.
- **Allowed-host two-person rule:** enforced in code (adder refused, If-Match, re-validation under `UPDLOCK`) and in SQL (CHECK `ApprovedBy <> AddedBy`, insert-as-Pending trigger, binding monotonic with DENY UPDATE and DELETE, Runner and Broker read-only).
- **Approval races and stale content:** hashes are recomputed under the connection, version and revision locks and compared with the stored and echoed values. Saves supersede a Pending submission (triggers), and legacy publish and activate refuse owned objects.
- **SSRF:** the Platform API never fetches (it inserts rows only). The Runner applies the URL rule again, then the outbound policy, the private-address block and the connect callback, with a 2 MiB and 15 s import bound, a 64 KiB and 10 s probe bound, and a content-type allow-list.
- **Tenancy:** every store statement filters by the principal's tenant, and foreign ids give the same not-found. Import jobs are additionally filtered by requester.
- **Audit content:** host and port only. There are no paths, queries, secrets, tokens, vault paths or key ids, and the hashes are typed as digests.
- **Preview:** the preview is a type skeleton capped at 512 characters, with leased values scrubbed from keys.
- **Rate limits:** per tenant, per user and per connection for tests, and per user and per tenant for imports.
- **Console:** every server-supplied manifest, proposal, preview and name is rendered as text. There is no `dangerouslySetInnerHTML` or `href`/`src` built from server data in `connectors/`, and type icons are inline SVG with no external reference.

### 11.4 Tests run (AgentPlatformWizard)

CredentialHosts suite 92/92; CredentialBroker filtered (HostBinding, ProbeLease, BrokerAudit, PolicyEvaluator, RealStore, RealDb) 77/77;
AgentToolkit filtered (TestRequestPathRule, TestResponsePreview, SsrfConnectCallback, SampleRequestProposal, ConnectionProbe, HttpDefinitionEngine)
100/100; AgentCatalog filtered (Connection*, EngineDescriptor, ConnectorDefinition*) 153/153; WebApiGateway filtered (ConnectionTestRequest,
ConnectionWizard*, CredentialScopes, PlatformRouteEnumeration) 120/120; AgentRunner filtered (ConnectorHostBinding, DraftCredentialedTest,
WizardFetchRunner, ConnectionTest*) 26/26; Console vitest (`agent-hub/connectors`, `typeIcons`, `HttpConnectionWizardClients`) 203/203.
Probe: `ZzSecurityProbeTests.Probe_InsertedDraftAuthor_CanApprove` passed (that is, it confirmed the WA-F01 hole), then was deleted.

**Verdict: needs revision.** One blocking finding (WA-F01). WA-F02 goes to the owner as a spec question (Q4). WA-F03 to WA-F09 are follow-ups and
do not block part A.

### 11.5 Status after revision cycle 1 (Backend Dev, 2026-11-19)

Server side only; the Console follows. Code commits: `2bc02d1d` (fixes and tests) and `3dfc4c71` (the remaining tests, documentation pass and this table). Migration `0054` was edited **in place** (it is unmerged and idempotent; the journal row of a database that already ran it must be deleted before the tool is run again, which is what was done on `AgentPlatformWizard`); `0053` is unchanged. No `0055` was added.

| Id | Status | Fix and where | Tests |
|---|---|---|---|
| WA-F01 | **Closed** | (a) `ConnectorDefinitionService.SaveDraftAsync` and `ImportAsync` (manifest, OpenAPI, Postman, and the import-by-URL accept that goes through it) refuse an OWNED definition with 409 `USE_CONNECTION_WIZARD` before parsing anything. (b) New `connectors.DefinitionDraftContributors` filled by `TR_ConnectorDefinitionVersions_Wizard` (now `AFTER INSERT, UPDATE`, cheap exit for unowned definitions) and, when a definition becomes owned, by `TR_ConnectorDefinitions_OwnerGuard`; `SqlConnectionApprovalStore` adds those users to the bundle's contributors (so the service check and the view see them); triggers 50494 and 50495 also refuse a contributor to the submitted `DefinitionVersionId`. | `ConnectionApprovalTests.InsertedDraftVersionAuthor_Refused` (service, trigger 50494, trigger 50495), `.DraftVersionEditWithoutDraftRevision_Recorded`, `.VersionContributorRow_BlocksTheSqlBackstopToo`; `OwnedDefinitionLegacyRouteTests.LegacyDraftSave_Refused`, `.FileImport_IntoOwnedDefinition_Refused` (manifest, openapi, postman), `.ImportByUrlAccept_IntoOwnedDefinition_Refused`, `.UnownedDefinition_KeepsItsLegacyRoutes`; Gateway `ConnectionWizardHttpTests.LegacyDraftRoutes_RefuseAnOwnedDefinition` |
| WA-F02 | **Closed** (Architect decision) | New purpose `CredentialHostPurpose.TestRequest`; decision table row 4 now refuses an unbound scope for `BrowserSecureText`, `SampleRequest` and `TestRequest` even on an Active revision (`NoListNotPermitted`). Broker probe and Runner `ConnectionTestWorker` map the row's kind to the purpose; the Runner and the Platform API's advisory answer report `NoAllowedHosts`. Only Reachability, introspection and run calls keep `NoListLegacyAllow`. | `CredentialHostRulesTests.UnboundScope_DecisionByStateAndPurpose` (decision table), `.BoundScope_DecidesOnTheListAlone_ForTheNewPurposes`, `.DecisionTable`; `BrokerProbeHostBindingTests.ActiveOnUnboundScope_TestAndSampleRequest_Denied`, `.ActiveOnListedHost_TestAndSampleRequest_Granted`; Runner `DraftCredentialedTestTests.ActiveOnUnboundScope_TestOrSampleRequest_RunsUnauthenticated`, `.ActiveOnListedHost_TestRequest_UsesTheCredential` |
| WA-F03 | **Closed** | `SqlCredentialHostListReader` compares target type and scope name with an explicit `COLLATE Latin1_General_CI_AS` and normalises entries with the STORED target type. | `CredentialHostRevisionOneTests.CaseVariantOfABoundPair_IsStillBound` |
| WA-F04 | **Closed** | New `ICredentialHostListStore.DeleteExpiredPendingAsync` (`Status = Pending AND AddedAt < @Cutoff`); the lazy expiry writes an Error record `NOT_EXPIRED` after its Granted record when nothing was deleted. | `CredentialHostRevisionOneTests.DeleteExpiredPending_OnlyDeletesAStillPendingOlderRow`, `.LazyExpiry_NeverRemovesAnEntryApprovedInBetween` |
| WA-F05 | **Closed** | `ConnectionService.RequestConnectionTestAsync` refuses `TEST_PATH_INVALID` when the definition version cannot be read (and not-found for a missing connection); `ConnectionTestWorker` repeats `TestRequestPathRule` with the manifest's query credential parameter name before any lease. | `ConnectionTestRequestHardeningTests.TestRequest_WithUnreadableDefinition_IsRefused`; Runner `DraftCredentialedTestTests.PathWithTheCredentialParameter_SendsNothing` |
| WA-F06 | **Closed** | Every refusal of a sample request (and its rate-limit and open-test refusals) also writes `connectors.discovery.requested` Denied, host only. | `ConnectionTestRequestHardeningTests.RefusedSampleRequest_WritesADeniedDiscoveryRecord`, `.RefusedTestRequest_WritesNoDiscoveryRecord` |
| WA-F07 | **Closed** | `ImportUrlRule.IsSigned` scans the URL-decoded path segments with `SecretLikeContent`. | `SampleRequestProposalBuilderTests.ImportUrlRule_Codes` (path cases) |
| WA-F08 | **Closed** | New `POST /api/v1/connector-definitions/import/preview` (`ISpecImportService.PreviewFileAsync` over `IConnectorDefinitionService.PreviewImportAsync`): same importer and limits, nothing stored, audited as a discovery request (kind `ImportFile`). The Console can stop creating `wizard_import_*` definitions. | `FileImportPreviewTests` (OpenAPI, manifest, refusals, permission and audit), Gateway `ConnectionWizardHttpTests.FilePreview_OverHttp_StoresNothing`, `ConnectionWizardRoutePermissionTests` (new route) |
| WA-F09 | **Closed** | `ConnectionService` and `SpecImportService` write the REQUIRED Granted record under a pre-generated id before inserting the test or job row (`ConnectionTestSpec.TestId`, `ISpecImportStore.InsertAsync(..., jobId, ...)`); a limit refusal after it is followed by a Denied record. | `ConnectionTestRequestHardeningTests.TestAudit_IsWrittenBeforeTheRow`, `.ImportAudit_IsWrittenBeforeTheRow`, `SpecImportRequestTests.AuditDown_QueuesNothing` |

QA findings of the same cycle: QA-A02 `ConnectionWizardConcurrencyTests` (`TwoApprovers_ExactlyOneWins`, `ApproveVersusSave_NeverApprovesUnseenContent`, `TwoSubmits_ExactlyOnePending`, burst tests) and `CredentialHostRevisionOneTests` (`TwoApprovers_OfOneEntry_ExactlyOneWins`, `TwoIdenticalAdds_ExactlyOneRow`, `AddRacingAnApproval_BothSucceed_AndTheNewEntryStaysPending`), each gated and repeated 20 times; no race was exposed (the connection lock, the unique indexes and the tenant applock already serialise them). QA-A03 `ConnectionWizardConcurrencyTests.TriggerRefusal_AfterGrantedPreAudit_WritesAnErrorFollowUp`. QA-A04 redirect Theories over 301, 302, 303, 307 and 308 (`ConnectionTestAndPurgeTests.Worker_RefusesEveryRedirectStatus`, `WizardFetchRunnerTests.Redirect_Refused` (sample request and import), `DraftCredentialedTestTests.SameHostRedirect_NotFollowed` and `.OtherHostRedirect_NotFollowed_SecondServerSawNothing`). QA-A05 `RateLimitBoundaryTests`.

Re-review notes: a loser of the two-approver race has a Granted record followed by an Error record for the same submission id (the Granted record is written before the lock, by design: it can over-record, never under-record). The list's `toolCount` is a tenant-wide count (the tool catalogue is tenant scoped, so there is no per-caller project filter to apply).

### 11.6 Re-review (Security Engineer, 2026-11-19)

Scope: commits `2bc02d1d`, `3dfc4c71`, `dc5e3f8d` and `9d3d76e7` on `feat/connection-wizard`, read as code (migration 0054 as edited, the stores, services, Broker, Runner, Gateway and Console diffs), plus a throwaway re-probe of WA-F01 (written, run, deleted, never committed) and the suites below on `AgentPlatformWizard`.

| Id | Final status | Verified how |
|---|---|---|
| WA-F01 | **Closed** | Re-probe, three cases on the real stores and triggers, all passed: (1) the original scenario: B's legacy `SaveDraftAsync` and a manifest import with `DefinitionId` into the owned definition are both 409 `USE_CONNECTION_WIZARD`, and no Draft version is created; (2) a direct-SQL INSERT of an owned Draft version authored by B records B in `DefinitionDraftContributors`; A then saves the same content through the wizard and submits; B is listed as a contributor, the service refuses B (`ConnectorMakerCheckerException`), and a direct-SQL approval by B fails with 50494; (3) a direct-SQL UPDATE of A's submitted Draft version by B records B and supersedes the Pending submission; after A re-saves (A is `AuthoredBy` again) and resubmits, B is still refused by the service and by 50494. Code read: the version row is locked (`UPDLOCK, HOLDLOCK`) before the contributors are read in `LoadBundleAsync`, so no contributor can appear between the check and the publish. Ownership is set only on a definition the wizard has just created, and the owner-guard trigger records the current Draft author at that moment. Backstop 50495 filters on `Status = N'Pending'`, which is correct because the approval activates the revision before it marks the submission Approved. |
| WA-F02 | **Closed** (Architect decision) | `CredentialHostRules.Decide` row 4 covers `BrowserSecureText`, `SampleRequest` and `TestRequest`. The three mapping sites (Platform API advisory, Runner `ConnectionTestWorker`, Broker `ProbeCredentialBrokerService`) map the kind identically, and the outcome is reported as `NoAllowedHosts`. Only Reachability, introspection and run calls keep `NoListLegacyAllow`. |
| WA-F03 | **Closed** | The reader uses an explicit `COLLATE Latin1_General_CI_AS` on both statements and normalises with the stored target type. (The column-side COLLATE makes the lookup a scan, not a seek: a performance note only.) |
| WA-F04 | **Closed** | The DELETE is guarded by `Status = N'Pending' AND AddedAt < @Cutoff`, and an Error record `NOT_EXPIRED` follows when nothing was deleted. |
| WA-F05 | **Closed** | The Platform API fails closed on an unreadable schema. The Runner repeats `TestRequestPathRule` with the query credential parameter name before any lease. |
| WA-F06 | **Closed** | `DiscoveryDeniedAsync` runs on every SampleRequest refusal path (validation, rate limit, already open), host only. |
| WA-F07 | **Closed** | Decoded path segments are scanned with `SecretLikeContent`. |
| WA-F08 | **Closed** | See "Preview import route" below. |
| WA-F09 | **Closed** | The required Granted record is written under the pre-generated id before the row (tests, imports, file preview). See "Audit shape" below. |

Judgements asked for:
- **Audit shape (F09).** Accepted. A refused 409/429 test or import request leaves Granted then Denied with the same id, and the loser of the two-approver race leaves Granted then Error. This is the "audit before response" order: it can over-record and never under-record. The follow-up Denied or Error is best effort, so a lone Granted with no row can exist after a crash. Readers must therefore treat a Granted record as "authorised to attempt" and correlate it by id. See WA-F12.
- **0054 edited in place.** Accepted, because the script is unmerged (master's last script is 0052) and idempotent: an `OBJECT_ID` guard on the new table, `CREATE OR ALTER` on the triggers, and guarded grants. Any database that ran the pre-revision 0054 must have its journal row deleted and the tool re-run, as was done on `AgentPlatformWizard` (I checked that the live triggers there carry the new text). A database left on the old script fails closed, not open: the approval and submission reads query the missing table and error out. This applies to the owner's branch test database if it was migrated with the earlier 0054, and the Architect should say so in the merge note.
- **Preview import route** `POST /api/v1/connector-definitions/import/preview`. Accepted. It needs the `CanManageConnectors` policy plus the in-service `connectors.manage` guard, has the import body limit, and caps content at 2 MiB. The required Granted discovery record is written before anything is parsed. The route calls only `PreviewImportAsync`, which reaches no store. The importer receives text only and refuses any `$ref` that is not a `#/` fragment, so nothing external is fetched, and the importer folder has no HTTP or file access. The response echoes only the caller's own content, after conversion and validation. Persistence is covered by `ConnectionWizardHttpTests.FilePreview_OverHttp_StoresNothing` and `FileImportPreviewTests`. It has no rate limit: see WA-F11.
- **Connection summary `target` and `toolCount`.** Accepted. For REST, `target` is `Uri.Host` (plus a non-default port), which never includes userinfo, path or query. For relational connections it is `server[:port]/database`, the same fields any connection viewer already sees on the detail page; no user name and no secret. `toolCount` filters on the tool's tenant. The tool list itself is tenant-wide (its project filter is optional, and project names are withheld from non-members), so the count discloses nothing the list does not.
- **Contributor display names.** Accepted. `tenancy.Users.DisplayName` comes only through a join to `tenancy.TenantUsers` on the caller's tenant, with "Unknown user" otherwise. E-mail is never read. The Console renders names as text.
- **1205 retry on the summaries read.** Accepted. The statement is read-only and runs outside any transaction, the retry is limited to error 1205, and it stops after three attempts.

New findings (none blocking):

| Id | Severity | Blocking | Finding | Fix |
|---|---|---|---|---|
| WA-F10 | Info | no | The three kind-to-purpose switches end in `_ => CredentialHostPurpose.ConnectionTest`, so any unknown kind falls to the purpose that keeps `NoListLegacyAllow`. Today this is safe only because `CK_ConnectionTests_Kind` limits Kind to the three values. A fourth kind added without updating all three switches would fail open. | Map `"Reachability"` explicitly and refuse any other value with `HostInvalid` (fail closed), in all three sites. |
| WA-F11 | Low | no | The preview route has no per-user or per-tenant rate limit. Each call writes one required audit row and parses up to 2 MiB, so a `connectors.manage` holder can grow the audit chain and use CPU at will. The existing file-import routes share this property. | Follow-up: apply the import-by-URL limits (or a lighter per-user limit) to the preview and file-import routes. |
| WA-F12 | Info | no | The Granted-then-Denied/Error pattern under one id (F09, the approval race, WA-F04's `NOT_EXPIRED`) is not described in `docs/audit.md`. A reader counting Granted records would count attempts as actions. | Add a short "pre-audited actions" note to `docs/audit.md`: a Granted record followed by a Denied or Error record with the same id means the action was not applied. |

Tests run (`AgentPlatformWizard`, `-nodeReuse:false`):
- Throwaway re-probe: 3/3 passed, then deleted.
- AgentCatalog full suite: 719/721. The two failures are `AgentTemplateServiceTests.List_DerivesStatusFromTheRealRegisteredEngines` and `.Use_PlannedTemplate_IsRefusedAndCreatesNothing`. They expect Relational to be missing, but master's relational merge (`25ec83f2`) now registers it. This branch does not touch templates, so they are not part of this chunk.
- AgentCatalog connector filter (Connection*, ConnectorDefinition*, EngineDescriptor, WizardRevisionCycleOne) with the probe: 181/181.
- CredentialHosts: 109/109.
- CredentialBroker (HostBinding, ProbeLease, BrokerAudit, PolicyEvaluator, RealStore, RealDb): 81/81.
- AgentToolkit (TestRequestPathRule, TestResponsePreview, SsrfConnectCallback, SampleRequestProposal, ConnectionProbe, HttpDefinitionEngine, ImportUrl): 106/106.
- WebApiGateway (ConnectionTestRequest, ConnectionWizard*, CredentialScopes, PlatformRouteEnumeration, ConnectorDefinition*): 126/126.
- AgentRunner (ConnectorHostBinding, DraftCredentialedTest, WizardFetchRunner, ConnectionTest*), Broker on 8843: 43/43.
- Console vitest (`agent-hub/connectors`, `HttpConnectionWizardClients`, `addConnectionHelp`): 217/217.

**Verdict: sign off for part A.** WA-F01 to WA-F09 are closed, and the new findings WA-F10 to WA-F12 are follow-ups. This sign-off does not cover the full AgentRunner suite required before merge (CLAUDE.md); that remains the Architect's gate.

## 12. Part B security review (Security Engineer, 2026-11-19)

Scope: deliverable 8, commits `be7a3073..9319e26f` (server, Data Dev) and `5cc9bce1` (Console) on `feat/connection-wizard`, migration `0055_Connectors_RelationalWizardWiring.sql` (provisional). Method: code read of the login source, the Broker probe and run-lease paths, the engine session (bound server, S1, S2, S3), the authoring, details and job APIs and stores, the approval branch, the Runner composition and the Console panels; the suites below on `AgentPlatformWizard`; and one throwaway probe test (written, run, deleted, never committed) that confirmed WB-F01.

### 12.1 Findings

| Id | Severity | Blocking | Finding (file:line) | Fix | OWASP |
|---|---|---|---|---|---|
| WB-F01 | High | **yes** | **A Draft Test or Discover can send the tenant's SQL login to a server that is not on the scope's allowed-hosts list (time-of-check to time-of-use).** For a job (probe) lease the Runner makes no host decision of its own: `BrokerDatabaseLoginSource.cs:117-120` sets `hostPolicy = "BrokerDecided"` and only the Broker decides, on its OWN read of the details (`EfProbeRelationalJobReader.cs:54-60`, `ProbeCredentialBrokerService.cs:271-293`). The Runner then dials the server from ITS read (`RelationalConnectionResolver.cs:74` then `:86`) and stamps `BoundServer` from that same read (`BrokerDatabaseLoginSource.cs:165`), so the open-time assertion (`SqlServerCallSession.cs:99-107`) compares the Runner's read with itself and never with what the Broker approved. Draft details stay writable while a job is Pending or Running: `SqlRelationalDetailsStore.WriteInAsync` (`:80-113`) and trigger `TR_RelationalConnectionDetails_DraftOnly` (0052) check only that the revision is a Draft. Scenario (one person with `connectors.manage`): save Draft details with server X (on the operator's `RelationalEngine:AllowedServers`, not on the scope's list), request a Test, and keep saving the details alternately as X and Y (Y listed). When the Runner reads X and the Broker then reads Y, the Broker grants (Y is listed), the Runner binds the login to X and sends the username and password to X in the TDS login; a Discover also returns X's metadata. The window is tens of milliseconds and the rate limits allow 10 requests per user per minute and 60 probe leases per tenant per hour, so a few tries are enough. This defeats W32 and the two-person allowed-hosts control for Drafts (the CC-F02 class that part A closed for HTTP, where the Runner decides on its own URL as well as the Broker). The throwaway probe confirmed the Runner half: with a host policy that refuses everything, a ConnectionTest request for `unlisted.example.test` is delivered, bound to `unlisted.example.test:1433`, and the host policy is never asked. Spec 5.6.3 orders "the host decision (in the login source, before the lease)" for every connect, so this is an implementation slip, not a spec gap. | Any one of these closes it; (a) plus (b) is recommended (defence in depth). (a) The login source decides the host for jobs too, on the Runner's own read, before the probe lease: the job's revision state (Draft or Active), target type and scope come from the same tenant-filtered read as the details (extend `IRelationalConnectionDetailsReader` or the job target), purpose `ConnectionTest` or `Introspection`. Both reads must then be listed, and the Runner dials the one it checked. (b) The Broker returns the server and port it decided on in the probe lease (`ProbeLeaseContract`), and the Runner stamps `BoundServer` from the Broker's answer, so `LOGIN_HOST_MISMATCH` fires when the two reads differ. (c) Optional: refuse a details save while the connection has a Pending or Running job (`WriteInAsync` already holds the connection lock that `SqlRelationalJobStore.InsertAsync` takes). Tests: `BrokerDatabaseLoginSourceTests.JobLease_ServerNotListed_NoLease` (Draft and Active), `.JobLease_BoundToTheServerTheBrokerDecided`; [DB] `RelationalWizardTests.DetailsSave_WhileJobOpen_Refused` if (c) is taken. | A01, A04 |
| WB-F02 | Medium | no (spec escalation, Q5) | **An unbound `Relational` scope delivers a SQL login to any operator-listed server once the revision is Active.** `CredentialHostRules.cs:120-127` gives `NoListLegacyAllow` to Active revisions for every purpose except BrowserSecureText, SampleRequest and TestRequest, so relational run calls, Tests and Discovers on an unbound scope are allowed (Broker `ProbeCredentialBrokerService.cs:10-13`, run lease `PolicyEvaluatorService.cs:153-160`, Runner `BrokerDatabaseLoginSource.cs:100-115`). Migration 0055 (`:156-158`) seeds `('Relational','db-read')` with no list, so the demo scope starts unbound. Relational credential delivery is new in this chunk, so there is no legacy behaviour to keep (the WA-F02 reasoning). E2 lets any tenant target any operator-listed server, so with no list the only boundary is one approval: the approver's credential line says "no list", but nothing stops it. | Owner or Architect decision: treat target type `Relational` like the new purposes (unbound refuses every purpose, outcome `NoAllowedHosts`), so an Admin pair must list the server before any SQL login leaves the vault. This is one more condition in `Decide` (it already receives the target type) and the matching Runner, Broker and advisory wording. | A01, A04 |
| WB-F03 | Low | no | The legacy `ConnectionService` routes are not relational-aware. `ConnectionService.cs:539` and `:191` call `ConnectionContentChecker.Check` with the default engine `HttpApi`. A Relational definition published through the API can therefore get a legacy connection with an `HttpApi` credential pair and a base URL; `PUT .../draft/relational-details` then accepts it (it checks only `EngineType = Relational`), and the legacy activation needs only a different author. Today this fails closed: the Broker refuses the run lease (`PolicyEvaluatorService.cs:165-169`, target type mismatch) and the probe (`ProbeCredentialBrokerService.cs:279`). But such a connection reaches Active outside the one-approval bundle, without `RelationalDetailsChecker` at activation and without the details in a hash. | Refuse Relational definitions on the legacy create, save-draft and activate routes with 409 `USE_CONNECTION_WIZARD` (as owned definitions already are), or pass the definition's engine to the checker and add the details check and hash to the legacy activation. Test: `OwnedDefinitionLegacyRouteTests.RelationalDefinition_LegacyRoutes_Refused`. | A04 |
| WB-F04 | Low | no | `docs/secrets.md` ("Probe lease" paragraph, line 104) still says a Draft revision is probed without a credential. Since part A (W8) and now W31, a Draft on a bound scope's listed host does get the credential. An operator who reads the document would underestimate what a Draft Test can do. | Reword: a Draft gets the probe credential only for a host on a bound scope's allowed-hosts list (a second Admin approved it); otherwise it runs without one. |  |
| WB-F05 | Info | no | `DatabaseLogin.Dispose` runs the revoke synchronously: `BrokerDatabaseLoginSource.cs:184-194` blocks on `Task.Run(...).GetResult()` for up to the 20 s budget, on the activity or job thread. When the Broker is slow, every relational call holds a worker thread for 20 s after it finishes. This is not exploitable across tenants (the TTL and reaper still apply), but it is a cheap self-inflicted slowdown. | Fire and forget the revoke with its own budget (or offer `IAsyncDisposable` on the login), keeping the TTL and reaper as the backstop. |  |
| WB-F06 | Info | no | S1's fingerprint covers only the Runner's own `ConnectionStrings:*` (`RelationalEngineServiceCollectionExtensions.cs:73-75`). Outside Development the same-instance rule covers every database co-located with them. A platform database on another instance that the Runner holds no connection string for (for example a split Broker, Keycloak or audit database) is protected only by the operator list and `PlatformEndpoints`. | Optional: an operator list `RelationalEngine:PlatformConnectionStrings` (vault-served) added to the fingerprint, or a start-up warning that names how many platform databases were fingerprinted. Record it as residual risk R-W9. |  |

### 12.2 Builder-declared deviations

| Deviation | Verdict | Reason |
|---|---|---|
| `BrokerDatabaseLoginSource` in AgentRunner.Infrastructure | Accepted | It is what 5.6.1 specifies. The RelationalEngine projects stay Broker-free, and the architecture test keeps the SqlServer adapter and driver out of the Platform API. |
| `BoundServer` = `DatabaseServerKey.For(server, port)`; host decision with `CredentialHostNormalizer` | Accepted as a comparison key, **ineffective as built**: see WB-F01 | Both sides of the open-time comparison come from the Runner's single read, so the different normalisers create no mismatch class. They also prove nothing about what the Broker decided. `DatabaseServerKey` drops a named instance, which matters only in Development (named instances are refused elsewhere). |
| Flat cost-guard fields | Accepted | `CostGuardMode` and `CostGuardLimit` have a CHECK and an FK, are frozen with the revision by trigger 50471, are in the revision hash (`ConnectionHashes.cs`), and are shown in the approver's diff (`RevisionDiffBuilder`). The Runner reads them typed. A null limit is written as 0, which is unambiguous because Custom needs 1 or more. |
| `DatabaseLogin` release callback | Accepted | It runs once, after the buffer is zeroed, and never throws. Blocking: WB-F05. |
| `IConnectionTypeRegistration.RequiresRegisteredEngine` default member | Accepted | The default (`false`) keeps REST unchanged. SQL Server opts in, so its card stays "coming soon" until a Runner reports the engine. |
| Placeholder `pending_discovery` operation refused at approval | Accepted | It is a `describeSchema` of `dbo.pending_discovery`: harmless even if it ran. Approval refuses it with `DISCOVERY_REQUIRED` (`ConnectionApprovalService.cs`), and owned definitions cannot be published by the legacy route. The string match can only over-refuse. |
| `EngineManifestValidator` implicit conversion | Accepted | It builds the same `AllowListStatementValidator` that production uses. The relational branch is chosen by the definition's engine, so an HTTP definition cannot be validated with the relational rules or the other way round. |
| Job-store claim as one autocommit statement | Accepted | `UPDLOCK, READPAST, ROWLOCK` with the update in one statement means no double claim and no external call under a lock. The completion updates are conditional on Running and on the kind. |
| Shared-memory transport for `127.0.0.1\SRI` (connects as `lpc:localhost\SRI`) | Accepted | It needs `IsDevelopment`, a named instance (the instance form is itself accepted only in Development) and every resolved address being loopback (`SqlServerCallSession.cs:161`). It changes only the transport. The target policy, the operator list and `PlatformEndpoints` run before it, and S1 runs after open on whatever was reached. In Development S1 refuses a platform database name on the platform instance (W35 live test `AliasesOfThePlatformDatabase_Refused`). It cannot be used outside Development. |
| Machine-name alias of the platform DB refused by the address policy before S1 | Accepted | That is defence in depth: the name resolves to a non-loopback address outside any allowed range. S1 remains the authoritative check if an operator ever lists the name. |
| Legacy `ConnectionService` routes not relational-aware | Accepted only as fail-closed | See WB-F03 (follow-up). A relational connection created through a legacy route gets no SQL login from the Broker (target-type mismatch), so no credential and no host binding are bypassed today. |
| `('Relational','db-read')` seeded into `registry.AllowedCredentialScopes` | Accepted as operator data | It is only a name; nothing is in the vault. Its unbound state is WB-F02. |
| Three existing tests switched to cost guard Off | Accepted | Each sets `CostGuardMode.Off` on its own details (timeout and cancellation proofs that need a huge query). The default stays on, and `CostLimitSetByDefault` and `CostLimitRefusesCrossJoin` prove it with the read-only login. |

### 12.3 Properties verified (no finding)

- **Operator list and allowed hosts on Active run calls:** the Runner decides on its own read (Active state, purpose RunCall) before the lease. The Broker decides again on the connection's Active revision details, with the target type and scope matched. The connect path runs `CheckDetails`, one DNS resolution, `CheckResolved` on every address, connect by IP, then S1. Active details cannot change (trigger 50471). The off-list path is the Draft job lease only (WB-F01).
- **S1:** the identity query is the first command after `OpenAsync`, before the settings batch and `DB_NAME()`. An unreadable fingerprint refuses everything (`PLATFORM_IDENTITY_UNAVAILABLE`, 15 s back-off), and a failing or empty identity row refuses too. GUID and AG-group matches refuse in every environment; the instance match refuses outside Development. The Runner composes the real fingerprint source over its connection strings.
- **S2:** the validator allows two-part names at most and refuses `sys`/`INFORMATION_SCHEMA` in any part and `sys*`/`spt_*` objects. The manifest parser and the proposal builder use the shared rule, which refuses non-printable-ASCII and padded identifiers. The runtime backstop `object_id > 0 AND is_ms_shipped = 0 AND schema not in (sys, INFORMATION_SCHEMA)` is in `ObjectColumns`.
- **S3:** the default is on (100), the operator value is clamped to 1 to 10,000, and the setting is part of the fixed batch as a typed integer. Off and Custom are revision content that needs the one approval by a second person. Error 8649 maps to `DB_QUERY_TOO_EXPENSIVE`.
- **Material:** the secret must be exactly `username`/`password` (ordinal keys; extra, missing or empty values are refused and revoked). The password goes into the pinned buffer and then a `SqlCredential`, never a connection string. Logs carry ids and exception types only. The Broker probe wire record redacts `PrintMembers`. The E2E lab proof searched audit rows, lease rows, logs and `dt.History`/`dt.Payloads` for the marker password (closes R45).
- **Leases:** a run call takes one lease per call (90 s request, Broker clamp) and revokes on dispose. A job takes the run-less probe lease: the tenant must equal the token's, the job must be Running, the revision Draft or Active, the target type `Relational`; the TTL is `ProbeMaxTtl`; there is one open lease per job (EXISTS check plus filtered unique index); it counts toward the probe cap and quota and needs `svc.credentials.probe` (Runner only). Unknown, foreign or finished jobs get one single denial.
- **Integrated source:** composed only when the environment is exactly `Development` and the opt-in is set. Otherwise the Broker source is the one `IDatabaseLoginSource` (the engine's `TryAdd` then does nothing). The adapter refuses an integrated login and an unbound SQL login outside Development.
- **W38:** the Platform API references only `RelationalEngine.Application`/`.Domain`; the architecture test excludes `.SqlServer`, `.Infrastructure` and the driver. The Platform API inserts job rows only.
- **Details API:** PUT needs `connectors.manage`, works on the Draft only (store plus trigger), is tenant-filtered (same 404), is policy-checked and secret-scanned, and has no user or password member; the save is a contributor save. GET needs `agents.view` (spec 5.6.4). The details are in the revision hash and the approver's diff.
- **Jobs:** rows carry ids and kind only. A required Granted audit record is written before the row; Denied follows a store refusal. One open job per connection; 10 per user and 30 per tenant per minute. The Runner audits through `IAuditWriter` with no address, and target refusals appear to the wizard as the generic `SERVER_NOT_ALLOWED`.
- **Console:** codes are worded locally; server names, items and descriptions are rendered as text. There is no `dangerouslySetInnerHTML` and no `href` built from server data. The Allowed-hosts link is shown only with `credentials.hosts.manage`; everyone else gets a sentence.

### 12.4 Tests run (AgentPlatformWizard, `-nodeReuse:false`)

- Throwaway probe `ZzWizSecurityProbeTests.Probe_JobLease_UnlistedServer_IsBoundAndDelivered`: passed, which confirms the WB-F01 Runner half. Deleted.
- AgentRunner (BrokerDatabaseLoginSource, RelationalWizardEndToEnd with the Broker-leased lab login, ConnectorHostBinding, DraftCredentialedTest): 42/42, plus the probe.
- RelationalEngine full suite (live and lab included, `.\SRI` sysadmin): 698/698.
- CredentialBroker (Relational, HostBinding, ProbeLease, BrokerAudit, PolicyEvaluator, Reaper): 81/81.
- AgentCatalog (Relational, Connection, ConnectorDefinition, ImportRateLimit, EngineDescriptor): 193/193.
- WebApiGateway (ConnectionWizard*, including the relational route matrix; PlatformRouteEnumeration; ConnectorDefinition*): 88/88.
- CredentialHosts full suite: 109/109.
- Console vitest (`agent-hub/connectors`, `HttpConnectionWizardClients`, `addConnectionHelp`): 250/250.
- Throwaway lab databases and logins (`DemoLabErpTest_Wiz`, `demolab_reader_test_wiz`, the engine suite's own `*_Rel` scratch copies) were checked as dropped afterwards.

**Verdict: needs revision.** WB-F01 is blocking (revision cycle 1 of part B). WB-F02 goes to the owner as a spec question (Q5). WB-F03 to WB-F06 are follow-ups. As for part A, this does not replace the full AgentRunner suite that must pass before merge.

### 12.5 Revision cycle 2: status of WB-F01 to WB-F06 (Data Dev, 2026-11-19)

Commits on `feat/connection-wizard`: `53e4b85c` (server, 1), `2f0a32e7` (server, 2) and the documentation and last-test commit that follows them (see `git log`). Migration `0055` was edited IN PLACE (still provisional; it holds the new trigger `TR_RelationalConnectionDetails_NoChangeWhileJobOpen`, error 50474): delete its journal row and re-run the tool on a database that already applied it.

| Id | Status | Fix | Tests |
|---|---|---|---|
| WB-F01 | **Closed** (a), (b) and (c) | (a) `BrokerDatabaseLoginSource` now decides the host itself for job leases: it re-reads the revision through the new `IRelationalLoginTargetReader` (state, target type, scope, server, port; SQL implementation `SqlRelationalLoginTargetReader`), refuses a changed server (`LOGIN_HOST_MISMATCH`, no lease) and asks `ICredentialHostPolicy` for the job's own scope, state and purpose before any probe request; the "BrokerDecided" skip is gone. (b) The Broker returns the normalised server and port it decided on in the probe lease and the run lease (`approvedServer`, `approvedPort`; `CredentialLease.ApprovedHost/ApprovedPort`, not persisted); the Runner compares them with the server it will dial, refuses `LOGIN_HOST_MISMATCH` (lease revoked, audit reason `ApprovedServerMismatch`, no login handed out) on any difference or when none is reported, and stamps `BoundServer` from the Broker's value. (c) `SqlRelationalDetailsStore.WriteInAsync` (details route) and a wizard save that CHANGES the details of an existing Draft refuse with 409 `JOB_OPEN` while a Pending or Running relational job exists (under the connection lock the job insert also takes); the trigger is the database backstop (a no-op update is allowed). | `BrokerDatabaseLoginSourceTests.JobLease_ServerNotListed_NoLease` (Test and Discover, Draft and Active), `.JobLease_TargetNotReadable_NoLease`, `.JobLease_BoundToTheServerTheBrokerDecided` (a details-reader fake answering X then Y: deterministic time-of-check to time-of-use; a Broker approving another server; an older Broker reporting none), `.RunCall_BrokerApprovedOtherServer_RevokedAndRefused`; Broker `BrokerRelationalProbeTests.RelationalJob_Granted_TtlProbeMax` and `BrokerRelationalRunLeaseTests.ListedServer_Granted_ReturnsTheDecidedServer` (the lease names the decided server and port); `RelationalJobTests.DetailsSave_WhileJobOpen_Refused` (route, wizard, trigger, release after the job ends) |
| WB-F02 | **Closed** (Architect decision) | `CredentialHostRules.Decide` row 4b: an unbound Relational scope refuses every purpose, Draft (`NoListDraft`) and Active (`NoListNotPermitted`); the Broker refuses a Relational run lease that names no connection (`HostBindingRequired`); the Runner source, the Broker probe path, the "no allowed hosts" warning of the scope list, `docs/secrets.md` and the decision-table comments say so. | `CredentialHostRulesTests.UnboundRelationalScope_RefusesEveryPurpose`, `.BoundRelationalScope_DecidesOnTheList`, `.UnboundRelationalScope_WarningSaysNothingIsSentWithoutAList`; `BrokerRelationalProbeTests.RelationalJob_UnboundScope_RefusesEveryPurpose`; `BrokerRelationalRunLeaseTests.ForeignUnknownNonRelationalAndUnbound_DeniedIdentically_AndAudited`, `.RelationalRequest_WithoutConnection_Refused`; `BrokerDatabaseLoginSourceTests.UnboundScope_EveryPurpose_NoLease` |
| WB-F03 | **Closed** | `ConnectionService` create, save-draft-revision and activate refuse a Relational definition or connection with 409 `USE_CONNECTION_WIZARD` (`RefuseRelational`). | `OwnedDefinitionLegacyRouteTests.RelationalDefinition_LegacyRoutes_Refused` |
| WB-F04 | **Closed** | `docs/secrets.md` "Probe lease": a Draft gets the probe credential only for a host on a bound scope's list (a second Admin approved it); otherwise it runs without one. | documentation |
| WB-F05 | **Closed** | `DatabaseLogin` dispose starts the revoke (its own 20 s budget) and waits at most 2 s; the revoke carries on in the background and the lease TTL and the Broker reaper remain the backstop. | `BrokerDatabaseLoginSourceTests.Dispose_WithASlowBroker_ReturnsWithinTheShortBound` |
| WB-F06 | **Recorded** as residual risk R-W9 (section 8) | The optional operator list of extra platform databases is not built. | none (documentation) |

QA findings of the same cycle that touch this document:
- **QA-B08 (machine-name alias):** the test column of W35 lists `AliasesOfThePlatformDatabase_Refused` with the machine name; that alias is refused by the ADDRESS policy before S1 is reached (the name resolves to a non-loopback address outside any allowed range), not by S1. S1 is the authoritative check if an operator ever lists the name. `localhost\SRI` and `127.0.0.1\SRI` do reach S1.
- **QA-B08 (`IdentityQueryOverrideForTests`):** `SqlServerRelationalProvider.IdentityQueryOverrideForTests` (and `ExpectedDatabaseOverrideForTests`) are internal test seams visible to the test assembly only; they are null in production and no configuration, environment variable or request can set them. They exist to prove that a failing or empty identity query refuses the connection (`PlatformDatabaseGuardLiveTests.IdentityQueryFails_Refused`).
- **QA-B01:** `SqlRegisteredEngineSource` now reports `Relational -> { SqlServer }` (tests `SqlRegisteredEngineSourceTests`, `ConnectionWizardHttpTests.ConnectionTypes_SqlServerCard_*`); the part A "sql-server is coming soon" tests build their catalog from explicit registrations or a pinned engine source, so none depends on suite order.
- **Tool authoring over a Relational definition (closed in cycle 2):** `SqlToolCatalogStore.ResolvePinAsync` validates the pinned version with the engine-aware validator and the registered engines (a Relational version that no longer parses, or an unregistered engine, is `DEFINITION_INVALID`), derives the model's input schema from the published declaration only (`RelationalToolSchemaDeriver`), refuses fixed parameters for Relational tools, and writes the same connector shape as every definition-backed tool (HttpApi + `definition`, credential pair copied from the active revision). The model still cannot choose the connection, scope or SQL (R26); the engine rebinds the arguments against the declaration. Tests: `RelationalDraftToolTests`, `RelationalToolSchemaDeriverTests`, and the end-to-end proof now authors and publishes its tool through the catalog path.


### 12.6 Re-review (Security Engineer, 2026-11-19)

Scope: `53e4b85c`, `2f0a32e7`, `2e50e43b`, `3421ae2c`, `fef93866` (server) and `58ee8530` (Console) on `feat/connection-wizard`, plus the docs-only merge `a3e8e406`. I read the code: the login source, the target reader, the Broker probe and run-lease paths, the 0055 trigger, the wizard and details stores, the tool pin, the schema deriver, the runtime dispatch, the approval hashes and the Console diff. I also ran a throwaway re-probe of WB-F01, which was written, run and deleted, and never committed.

| Id | Final status | Verified how |
|---|---|---|
| WB-F01 | **Closed** | Throwaway `ZzWizSecurityReprobeTests` (5/5 passed) used the real `RelationalConnectionResolver` over the real `BrokerDatabaseLoginSource`, with recording fakes for the details reader, the target reader, a host policy that lists only named hosts, and the Broker. (1) The Runner dials X (not listed) and its second read says Y (listed), for Draft Test and Active Discover: `ServerChanged`, no probe lease requested, no login. (2) Both Runner reads say X (not listed) and the Broker would approve X: the Runner's own decision (purpose ConnectionTest, host X) refuses `HostNotListed` and requests no lease. (3) Both Runner reads say X (listed) but the Broker approved Y: `LOGIN_HOST_MISMATCH`, every issued lease revoked, audit `ApprovedServerMismatch` with Delivered=false, and no password in the record. (4) A case variant of the dial target is bound to the key of what is dialled. Code read: the dial target (`details` from the resolver), the Runner's own read and the Broker's approved value must all be equal, and `BoundServer` is stamped from the Broker's value, so the open-time assertion in `SqlServerCallSession` now compares against what the Broker decided. Run calls get (b) as well, which also catches an Active revision that changes between the runtime's read and the Broker's read. (c) `EnsureNoOpenJobAsync` runs under the connection lock that the job insert takes (`SqlRelationalJobStore` UPDLOCK, HOLDLOCK). The wizard save compares with C# record equality, and trigger 50474 is the backstop. |
| WB-F02 | **Closed** (Architect decision) | Row 4b in `CredentialHostRules`. The Broker refuses a Relational run lease that names no connection (`HostBindingRequired`), and the probe path refuses an unbound scope for every purpose. Runner unit test `UnboundScope_EveryPurpose_NoLease`. |
| WB-F03 | **Closed** | `RefuseRelational` runs on create, save-draft and activate, keyed on the definition's engine column. |
| WB-F04 | **Closed** | `docs/secrets.md` reworded as asked. |
| WB-F05 | **Closed** | Dispose waits at most 2 s with `Task.Wait`. The revoke keeps its own 20 s budget, logs failures by type only and never throws, and the TTL and reaper remain the backstop. Accepted. |
| WB-F06 | **Accepted as residual risk** R-W9 | Documentation only, as recommended. |

Judgements asked for:
- **Tool pin over Relational definitions.** Accepted. The version, the connection and the Active revision are each read with `TenantId = @T`. The connection must belong to the version's definition. Connections are tenant-scoped (no project column), so there is no cross-project axis and pinning across tenants returns the single PIN message. A pin cannot widen what the engine reads: the operations come only from a Published, maker-checked version; fixed parameters are refused; the derived schema is a closed object built from the declaration; the record cap must be at least 1 and no more than the connection cap. At run time `RelationalToolRuntime` checks the definition and connection match, the credential pair (`CONNECTION_CHANGED`), the manifest hash and the operation kind. It rebinds the arguments against the declaration, re-runs the read-only validator and takes the effective cap as min(revision, tool, operation). The pin branches on the manifest's `engine` text, while the runtime branches on the definition's engine column. The two agree only because publishing refuses `ENGINE_MISMATCH` (WB-F07).
- **Editing an Active connection through the wizard PUT.** Accepted. With no Draft revision, the save inserts a new Draft revision and its details row. The Active details stay frozen (trigger 50471). The caller becomes the revision author, so the contributor triggers record them. The approval recomputes `ConnectionHashes.Revision(content, RelationalDetails)` under the lock, runs `RelationalDetailsChecker.CheckRecord` and shows a diff of the server, port, database, encryption and cost-guard fields against the Active details. A login change, meaning a new scope, is revision content under the same one approval. A Draft Test on the new scope needs the server on that scope's bound list, and tools pinned to the old scope fail closed with `CONNECTION_CHANGED` after activation. JOB_OPEN applies to an existing Draft; a newly inserted Draft cannot have a job yet.
- **`hostDecision`.** Accepted. It is set only on a finished `LOGIN_REFUSED` job, behind `agents.view`, tenant-filtered (the same 404), and limited to Listed, NotListed, NoAllowedHosts or Unknown. It says nothing about any server other than the job's own server, which a `connectors.manage` holder chose, and a refused lookup becomes Unknown without logging a value. It is computed when the job is read, not when it ran, so it is advice only (WB-F09).
- **Broker race loser.** Accepted. After a failed record write, the backend lease is revoked first. A remaining outstanding lease for the same owner then turns the failure into `ProbeLeaseOutstanding` through `DenyAsync`, which writes a `ProbeDenied` audit record, best effort, as for every denial.

New findings (none blocking):

| Id | Severity | Blocking | Finding | Fix |
|---|---|---|---|---|
| WB-F07 | Info | no | `SqlToolCatalogStore.ResolvePinAsync` chooses the Relational branch with `IsRelationalManifest(manifestJson)`, while `DefinitionToolRuntime` dispatches on `version.Engine`. They agree today only because publishing refuses `ENGINE_MISMATCH`. | Branch on the definition's `EngineType`, read in the same tenant-filtered query. |
| WB-F08 | Info | no | Trigger 50474 fires only on UPDATE and compares `ServerName` under the column collation. A DELETE plus INSERT of a details row, or a change the collation treats as equal, does not fire it. The application check and WB-F01 (a) and (b) are the real controls, so this is not exploitable. | Optional: also cover DELETE and compare with a binary collation. |
| WB-F09 | Info | no | `hostDecision` reflects the allowed-hosts list when the job is read, not when it ran. | Optional: describe it in help as "today's list". |

Tests run (`AgentPlatformWizard`, `-nodeReuse:false`):
- Throwaway re-probe together with `BrokerDatabaseLoginSourceTests`: 35/35 passed (5 probe cases and 30 existing). The probe file was deleted afterwards.
- Console vitest (`agent-hub/connectors`, `HttpConnectionWizardClients`, `addConnectionHelp`): 269/269.
- The targeted server suites (AgentRunner relational and host binding, CredentialBroker, AgentCatalog relational, connection, tool and legacy-route filters, CredentialHosts, WebApiGateway wizard) were still running at hand-back, and I have no result for them. The Architect should take their counts from the builder's run or re-run them, together with the full AgentRunner suite.

**Verdict: sign off for part B.** WB-F01 is closed by (a), (b) and (c) together, and WB-F02 to WB-F05 are closed. WB-F06 is residual risk, and WB-F07 to WB-F09 are follow-ups. As in section 11.6, this sign-off does not replace the full AgentRunner suite required before merge.

## 13. Final security sign-off (Security Architect, 2026-11-19)

Scope: `feat/connection-wizard` at `812baaee` (worktree `C:\wt\wizard`), read against this model (175a5e6e) and the reviews in sections 11 and 12. I read
the code where the design was refined: `CredentialHostRules.Decide` (rows 4 and 4b), the three kind-to-purpose mappings (Platform API advisory,
Runner `ConnectionTestWorker`, Broker `ProbeCredentialBrokerService`), the Broker run-lease host binding (`PolicyEvaluatorService.EvaluateHostBindingAsync`),
the relational job probe path, the HTTP engine's per-page host decision and the connect-callback binding (`HttpDefinitionEngine`,
`AgentToolkitServiceCollectionExtensions`), the platform-list check (`ConfigurationCredentialHostPlatformList`), the tool pin branch
(`SqlToolCatalogStore.ResolvePinAsync`), the import limiter composition and `docs/audit.md`. I also read the browser engine's planned adapter
(`C:\wt\browser`, `SecureTextGuard.cs` and its threat model 7.4) against the Domain contract.

### 13.1 Tests run (`AgentPlatformWizard`, `-nodeReuse:false`, `dotnet build-server shutdown` afterwards)

- CredentialHosts full suite: 116/116.
- CredentialBroker (HostBinding, Relational, ProbeLease, PolicyEvaluator): 60/60. The ERROR lines in the output are the one-open-lease race losers
  (ids and exception type only, no secret).
- AgentCatalog (ConnectionApproval, OwnedDefinitionLegacyRoute, RelationalJob, RelationalDraftTool): 36/36.
- AgentRunner `BrokerDatabaseLoginSourceTests` (fakes, no Broker port): 30/30.
- Presence check of the test names in section 6: every named control test exists, except two that were renamed and are covered by other tests:
  W33 `LeasedPasswordAuthenticates_MarkerNowhere` is `RelationalWizardEndToEndTests.WizardCreatedConnection_TestsAndDiscoversWithAVaultLogin_AndARunReadsThroughIt`
  (the marker search of section 12.3), and W19 `showsCredentialHostLine` is `ApprovalPanel.test.tsx` (`credential-line`, listed and not-listed cases).
- Not re-run by me: the full AgentRunner suite (the Architect ran it at this head: 842/844, the two failures passed in isolation), the
  RelationalEngine and [LAB] suites (section 12.4: 698/698 and the Broker-leased lab login, lab databases and logins dropped), WebApiGateway, the
  Runner HTTP suites that need the shared Broker port 8843, and the Console suite (section 12.6: 269/269 in the connectors scope).

### 13.2 Section 10 sign-off conditions

| Condition | Status | Evidence |
|---|---|---|
| W1-W23 named tests present and passing on `AgentPlatformWizard` | **Met** | Names present (13.1); suites green in 11.4, 11.6 and 13.1. |
| Inherited CC-22..CC-27, CC-31, CC-35, C2, C4, C8, C18, C21, C27-C29, C31, C33 still pass | **Met** | AgentToolkit, AgentCatalog, Broker and Runner suites green (11.6, 12.4); full AgentRunner 842/844 with both failures passing alone (Architect). |
| Full AgentRunner suite, and the Broker, Audit, WebApiGateway, AgentCatalog, AgentToolkit and CredentialHosts suites pass | **Met, with a recorded exception** | The AgentRunner run is the Architect's (842/844 as above). AgentCatalog 719/721 and the one Gateway template test fail only on `AgentTemplate*` tests that expect Relational to be unregistered. That breakage comes from master's relational merge (`25ec83f2`), not from this chunk. It still has to be fixed on master or here before the merge gate (owner: Backend Architect). |
| Q1-Q3 recorded in the ledger with the owner's answer or as open | **Met** | The ledger row records them as open. Q4 and Q5 are added below. |
| Part B: W29-W40 | **Met** | 12.3, 12.4 and 12.6. W32 holds only because of the WB-F01 fix: the Runner decides on its own read, the Broker returns the server it decided on, and the bound server is stamped from the Broker's answer. |
| R-controls touched (R10, R12, R13, R30-R40, R42-R47) | **Met** | RelationalEngine 698/698 live (12.4). R45 is closed by the marker search. |
| RelationalEngine suite and the [LAB] proof with a Broker-leased login; throwaway lab database and logins dropped | **Met** | 12.4. |

### 13.3 Brief security Definition of Done

| DoD item | Status | Where it holds |
|---|---|---|
| A Draft test gets the credential only for a listed host, with a plain message otherwise | **Met** | Row 3 of `Decide` (an unbound Draft is refused) and the bound list (row 2). The Runner decides before the lease and the Broker decides again from the revision row. The test then runs without the credential and the Console shows the exact text of 5.3 (W12, W22). |
| Redirects and other hosts refused | **Met** | Every 3xx is `REDIRECT_NOT_FOLLOWED` (QA-A04 theories over 301-308), `AllowAutoRedirect = false`, and the connect callback asserts the bound host. |
| Only Admins change the list, under a two-person rule | **Met** | `credentials.hosts.manage` is Admin only. A new entry is Pending; the approver must differ from the adder (code check plus the SQL CHECK); the binding cannot be removed by `app_role`; Runner and Broker only read (W5, W6). |
| Every attempt audited | **Met** | Request, list change, probe, lease and delivery are audited, both granted and refused (W7, W14). The Granted-then-Denied/Error shape is documented in `docs/audit.md`. |
| At run time no credential reaches a host off its list | **Met** (with WS-F01 below as hardening) | HTTP: a decision on every page URL before the lease, the bound host in the message options, and the connect-callback assertion before DNS. Broker run lease: host taken from the named connection's Active revision. Relational: the Runner decides on its own read, and the Broker-approved server must equal the dialled server (`LOGIN_HOST_MISMATCH`). |
| Sample request and import by URL run in the Runner only, under the outbound rules | **Met** | The Platform API only inserts rows (`NoDataSourceEgress`). The Runner re-applies the URL rule, the outbound allow-list, the private-address block and the connect callback. No redirects, no proxy, no decompression, and size and time bounds apply. An import never carries a credential. |
| One approval by a second person; the author is refused | **Met** | The submitter and every contributor are refused, including authors of an owned Draft version (WA-F01 closed). Hashes are recomputed under locks. SQL backstops 50494 and 50495 apply, and the legacy routes refuse owned and Relational objects (W18, WB-F03). |
| SQL Server connection tests and discovers with a vault-delivered login, and a run reads through it | **Met** | `RelationalWizardEndToEndTests.WizardCreatedConnection_TestsAndDiscoversWithAVaultLogin_AndARunReadsThroughIt` (Broker-leased lab login, 12.4). |
| S1 platform-database guard, S2 system objects, S3 cost guard | **Met** | 12.3 (S1 identity query first after open and fail closed; S2 shared rule plus runtime backstop; S3 default 100, and Off only through a second-person approval). Residual R-W9. |

### 13.4 Architect decisions: ratified or challenged

| Decision | Verdict | Note |
|---|---|---|
| WA-F02: `testRequest` and `sampleRequest` get no credential on an unbound scope, even when Active. Only Active reachability, introspection and run calls keep `NoListLegacyAllow` for HttpApi | **Ratified** | This is the model's own reasoning (no legacy behaviour to keep). It is tighter than 5.1.4 as written, and 13.7 records it as Q4 so the owner can confirm. All three mappings now name every kind and refuse an unknown one (WA-F10 closed), so a fourth kind cannot fall through to legacy allow. |
| WB-F02: an unbound Relational scope refuses every purpose | **Ratified** | This supersedes 5.1.4 for `Relational`. The Broker also refuses a Relational run lease without `ConnectionId` (`HostBindingRequired`). The seeded `('Relational','db-read')` delivers nothing until an Admin pair lists a server. WS-F01 is a hardening gap in how the Broker recognises `Relational`. Recorded as Q5. |
| Audit shape: Granted, then Denied or Error under the same id, means not applied | **Ratified** | This is the audit-before-response order: it can over-record and never under-record. `docs/audit.md` now carries the note (WA-F12 closed). |
| Draft tools only after approval | **Ratified** | Stricter than the brief; project access is checked with the same 404 before generation. |
| Relational tool pins stored as connector HttpApi plus operation `definition`, with the Runner dispatching on the pinned version's engine | **Ratified, with WB-F07 as a follow-up** | The runtime branches on the definition's `Engine` column (`DefinitionToolRuntime.cs:177`), so a Relational version never reaches the HTTP engine. The pin still branches on the manifest text (`SqlToolCatalogStore.cs:557`). The two agree only because publishing refuses `ENGINE_MISMATCH` and an engine cannot change. Branch the pin on the column as well. |
| Migrations 0053-0055 edited in place while unmerged | **Ratified** | The scripts are unmerged and idempotent (`OBJECT_ID` guards, `CREATE OR ALTER`, guarded grants). Any database that ran an earlier text, including the owner's `AgentPlatformOwnerTest` if it was migrated from this branch, needs its journal rows for 0053-0055 deleted and the tool re-run. A database left on the old 0054 fails closed. **Collision:** `feat/browser-engine` also uses 0053-0055. Whichever branch merges second renumbers to the next free numbers when it finishes. Because DbUp journals by script name, a renamed script runs again on databases that already applied it under the old name, so each script must stay re-runnable after the rename. Check this on a copy before merging. |
| Builder deviations (11.2, 12.2, `docs/architecture/relational-engine-shared-edits.md`) | **Ratified as the Security Engineer judged them** | No deviation widens credential delivery. The integrated login source stays Development-only and opt-in, and shared-memory transport is Development-only and loopback-only. |

### 13.5 Browser engine contract (record)

The Domain contract is what `SecureTextGuard`'s planned adapter needs: `ICredentialHostPolicy.EvaluateAsync(CredentialHostQuery)` with
`TargetType = "Browser"` (`CredentialHostNormalizer.BrowserTargetType`, equal to `BrowserConstants.CredentialTargetType`),
`CredentialRevisionState.Active`, `CredentialHostPurpose.BrowserSecureText`, and the page's top-level URL through `CredentialHostNormalizer.FromUrl`.
An unbound scope is refused (`NoListNotPermitted`, or `NoListDraft` for a Draft), a bound scope with no matching entry is refused (`HostNotListed`),
and an unreadable list is refused (`ListUnavailable`). Deliver only on `MayDeliver`. This matches the browser model's 7.4 ("an empty or unavailable list
refuses"). Points the adoption must carry:
- The match includes the **port**. `FromUrl` fills the scheme default, so a page on `:7801` needs an entry with `:7801`, while the interim start-host
  source compares the host only.
- The list allows a **one-label wildcard** for `Browser`, but the interim source matches exactly. The adapter should decide explicitly whether to accept
  wildcard matches for secure text; my recommendation is to refuse them (exact entries only) until the owner asks otherwise.
- Entries need a catalog row `('Browser', <scope>)` in `registry.AllowedCredentialScopes` (FK). An Admin adds them against the same platform list
  (`AgentToolkit:AllowedHosts`, `Connectors:AllowedPorts`) that the browser engine already uses.
- The frame-origin and same-handle checks of BE-C19 stay in `SecureTextGuard`; the host policy replaces only the host source.
- The scope's target type must be passed as the exact constant (see WS-F01).

### 13.6 New finding, residual risks and follow-ups

| Id | Severity | Blocking | Finding | Fix | Owner |
|---|---|---|---|---|---|
| WS-F01 | Low | no | **A case variant of `Relational` bypasses row 4b on the no-connection run lease.** `PolicyEvaluatorService.cs:156` and `CredentialHostRules.cs:128` recognise Relational with an ordinal comparison, while the other checks ignore case: the workflow scope declaration check (EF over a CI column), the binding reader (`COLLATE Latin1_General_CI_AS`, WA-F03) and the vault path (`StoreBackedSecretBackend` lower-cases). A caller holding `svc.credentials.lease` for a Running run whose workflow declares `Relational/db-read` can ask for `relational/db-read` with no `ConnectionId`. On an unbound scope that request reaches `NoListLegacyAllow`, and the same SQL login is issued with no host decision. The honest Runner always sends the constant (`BrokerDatabaseLoginSource`), and stored revisions are ordinal `Relational` (`ConnectionContentChecker`), so this needs a compromised Runner or a stolen Runner service key (the R-W3 class). Even so, it breaks the WB-F02 guarantee that an unbound Relational scope delivers to nobody. Found by code read, not proven by a test. | In the Broker, compare the target type with `OrdinalIgnoreCase` in `EvaluateHostBindingAsync`, or refuse any target type that is not ordinal-equal to its catalog value. Do the same in `Decide`. Test: `BrokerRelationalRunLeaseTests.CaseVariantTargetType_WithoutConnection_Refused`. Recommended before merge (a two-line change); otherwise it is the first follow-up. | Backend Dev |
| WB-F07 | Info | no | Tool pin branches on the manifest text | Branch on the definition's `EngineType` | Data Dev |
| WB-F08 | Info | no | Trigger 50474: UPDATE only, column collation | Cover DELETE; compare with a binary collation | Data Dev |
| WB-F09 | Info | no | `hostDecision` shows today's list | Help text "today's list" | UI Dev |
| WA-F11 | closed | - | `ImportRateLimiter` is composed for file import and preview. It counts in memory per Platform API process, so a scaled-out API multiplies the limit. | Move it to SQL when the API scales out | Backend Architect |
| Template tests | - | merge gate | `AgentTemplate*` tests expect Relational to be unregistered (master breakage from `25ec83f2`) | Update the tests on master or here | Backend Architect |

Residual risks accepted at sign-off: R-W1 to R-W3 and R-W5 to R-W9 as written in section 8. R-W4 holds as amended (HttpApi unbound Active
reachability and run calls only; unbound Relational delivers to nobody for an honest Runner, and for any caller once WS-F01 is fixed). The S3 cost
guard is an estimate (R-W8).

### 13.7 Owner questions still open

- **Q1** Two-person rule on allowed-host additions: built as designed; owner confirmation open.
- **Q2** Connections and credential scopes are tenant-level, so "allowed to use the scope" means tenant Admin plus the catalog; project scoping would
  be a spec change. Open.
- **Q3** Browser secure text refused on a scope with no list (the browser branch's interim start-host source until adoption). Open.
- **Q4** (WA-F02) Test and sample requests get no credential on an unbound scope even when Active. Architect decision built; owner confirmation open.
- **Q5** (WB-F02) An unbound Relational scope refuses every purpose, so an Admin pair must list the server before any SQL login is issued. Architect
  decision built; owner confirmation open.

**Verdict: signed off** for `build-connection-wizard` (parts A and B). This model has no blocking finding. WS-F01 is Low hardening, recommended
before merge. The merge gates outside this review remain: the full AgentRunner suite (done by the Architect), the `AgentTemplate*` tests broken
by master, migration renumbering against `feat/browser-engine`, and journal resets on databases that ran the earlier 0053-0055 texts.

## 14. Owner decision 2026-11-20: destination binding replaces the allowed-hosts lists (`build-destination-simplification`, not yet merged)

Recorded at the owner's decision; Security Architect decisions D1 to D5 of `build-destination-simplification` (ledger row). Supersedes D7 (section 5.1), the decision table of 5.2, W6, W7,
the list part of W8, W9, W12 and W15 ("credential only on a listed host"), R-W2, R-W3 (as amended in section 8) and R-W4, and amends R-W9.

**Owner's words:** "it should be a simple platform, easy navigatable and config without compromising security. All these allowed hosts will be part of any enterprise network and does not need
to enforced on this product"; "I cannot test this".

**Decision.** Network egress control belongs to the enterprise network (firewalls, proxies, network policy). The product enforces no host lists, server lists or port lists. What the lists
protected, a credential reaching a host nobody approved, is kept by binding: **a credential is delivered only to the destination of the connection revision a second person approved.**
Changing a connection's destination makes a new revision that needs approval again.

**The binding rule** (`CredentialHostRules.Decide`, pure; `SqlRevisionBindingReader` reads the revision row, its relational or mailbox details, its open submission time, and for the same
scope whether it was ever approved, its current Active destinations and other revisions' open claims; no cache; any read failure refuses):
1. The destination must be the revision's own (relational or mailbox server and port, or the base URL's host and port), normalised by `CredentialHostNormalizer`; the target type and scope must
   be the revision's own pair; an unknown, archived, Superseded or Discarded revision refuses.
2. An **Active** revision is delivered its credential for its own destination.
3. A **Draft** (D1) is delivered its credential only while it has an open (Pending) submission (any save supersedes it), only for its own destination, and then by the scope rule below
   (`ScopeBoundElsewhere` otherwise). A SQL Server Draft may be submitted before a table is chosen, so its login can serve Test and Discover; its approval still requires a chosen table.
   **Scope rule (Security Architect ruling, revision cycle 2, SE-D09 and SE-D10; replaces cycle 1's merged "bound destinations"):** the reader returns two SEPARATE sets for the tenant and the
   same (target type, scope), never merged: **Approved**, the destination of each connection's CURRENT Active revision, archived connections included (archiving only stamps ArchivedAt and
   leaves the Active revision in place); and **Claims**, the destinations and submission times of OTHER revisions' Pending submissions.
   - If any revision on the pair was EVER approved (Active or Superseded, any connection, archived included), the Draft is delivered only when its destination is in Approved. Claims are
     ignored entirely. A Superseded revision's destination is NOT matchable: a retired destination (a decommissioned or compromised server) never comes back without a second person.
   - Otherwise (a fresh scope), take the earliest submission time among all Pending submissions on the pair, the Draft's own included. The Draft is delivered only when every Pending submission
     at that earliest time names the Draft's destination: the earliest claimant is delivered; a later claim at the SAME destination widens nothing and is delivered; a later claim elsewhere is
     refused; a tie at the earliest time with different destinations refuses every claimant. A refused claim never makes another claim deliverable.
   Withdrawn, superseded or discarded claims never count. An unnormalisable destination in either set never matches (fail closed).
   **Option 2 (owner-approved 2026-11-25, `build-setup-getting-started`; Reviewed by Security Engineer (setup), 2026-11-25: approved.):** when the scope is already approved for EXACTLY this Draft's destination (the same
   normalised server and port as a current Active revision of the scope in the same tenant: the existing Approved set, archived Active revisions included per SE-D01, Superseded ones not per
   SE-D10), a Draft may use the credential for **Test and Discover only** (purposes ConnectionTest, SampleRequest, TestRequest, Introspection) WITHOUT being submitted. Reasoning: the second person
   already approved this credential for this very destination, so the Draft adds no new place the credential can go; the early submission only added a step and a Pending claim. Nothing else
   changes: a Draft at any other destination or on a never-approved scope still needs the early submission and the earliest-claim rule; a run purpose (RunCall), browser secure text and mailbox
   intake never get the shortcut, and a run needs an Active revision; the fixed protections still apply. The rule lives in the one shared decision (`CredentialHostRules.Decide`), so the
   Broker probe and the Runner agree. The Runner re-reads the revision before dialling and refuses `LOGIN_HOST_MISMATCH` when the server changed (`BrokerDatabaseLoginSource` step 2), and the
   Broker's `approvedServer` and `approvedPort` echo is compared with the destination decided on (step 4), so a Draft edited between the decision and the dial still gets no credential. The
   delivery is audited with hostPolicy `ApprovedDestination` (instead of `Bound`) on `broker.probe.granted` and the Runner's delivery records. The wizard save response carries a non-secret
   advisory `credentialApprovedForDestination` (same rule) so the Console can skip the early submit; the Broker still decides.
   **Owner decision 2026-11-25 (approver line and audit):** the final second-person approval stays required for every new connection. The approver's view carries `credential.serverApproved`,
   computed on the server by the same shared rule (information only; it changes no maker-checker check), and the Console shows "Server already approved for <scope>". An Option 2 delivery also records
   `revisionState` and `submitted` (the Draft's real submission state; false for an unsubmitted Draft) next to hostPolicy `ApprovedDestination` on `broker.probe.granted` and `runner.database.login-delivered`; a refusal is
   still audited Denied (`broker.probe.denied`) or Error (`runner.database.login-delivered`) with its reason, and the Console's automatic early submit is the same `POST /api/v1/connections/{id}/submit`, so it is audited as `connectors.connection.submitted` like a manual one.
   **Known limits of Option 2 (accepted, Security Engineer review 2026-11-25):**
   - (a) `CredentialHostNormalizer.FromServer` drops the SQL instance name, so `host\OTHER:port` equals an approved `host\SRI:port`. An unsubmitted Draft could therefore hand the login to
     another named instance on the same host. Follow-up: keep the instance name in the relational destination.
   - (b) The scheme is not part of the destination. Plain http is tolerated only in Development and Test.
   - (c) Scopes and the Approved set are tenant-wide, so a maker in another project of the same tenant can Test or Discover against an approved server without a pending submission. The only
     trace is the audit. This is an owner decision; restricting the Approved set to the Draft's project is the fix if wanted.
4. A run lease that names no connection (D2) is refused for Relational, mailbox and browser secure text, and for any scope a connection revision of the tenant references; a plain Credential
   asset scope no connection uses keeps the pre-existing behaviour.
5. The Runner keeps asserting the socket's actual destination before sending (`CredentialBoundHost`, `BoundServer`, `LOGIN_HOST_MISMATCH`), every page re-decided; no cross-host redirect.

**Fixed protections** (`FixedDestinationProtections`, `PlatformEndpointSet`; in code, no setting, no off switch): never the platform's own endpoints (derived from the host's own
configuration; the S1 fingerprint at database login); cloud metadata and link-local addresses refused everywhere; loopback and SQL Server named instances only when the host environment is
exactly Development, from `IHostEnvironment` (D3); private and intranet addresses allowed; IP shorthand and IDNA normalisation, DNS-rebind checks at connect time, read-only logins, redaction and
audit unchanged. The retired configuration keys are ignored and logged once by name. Revision cycle 1: the platform's own endpoints are also refused by RESOLVED address and port (SE-D05:
an IP literal or another alias of a platform server; the names are resolved, and the host's interface addresses added for wildcard listen ports, at start-up and every five minutes by
`PlatformEndpointAddressRefresher`) for HTTP, the browser proxy and the mailbox (SE-D08); IPv4-translated (`::ffff:0:0/96`) and local-use NAT64 (`64:ff9b:1::/48`, every RFC 6052 layout)
forms are judged as their IPv4 (SE-D06); the environment comes from `IHostEnvironment` only, else Production, never a configuration key (SE-D04). A Browser connection's `outboundHosts`
setting is deprecated and ignored (SE-D03).

**Audit.** Every delivery and refusal is still written through `IAuditWriter`; the host-policy attribute reads `Bound` or the refusal code. The `credentials.allowed-host.*` types stay
registered for old records.

**Residual risks (accepted by the owner's decision):**
- R-D1: outbound reach of a credentialed call is limited by the second person's approval of the destination plus the fixed protections, not by an operator list; an approver who approves a
  hostile destination sends the credential there (as R-W1).
- R-D2: unauthenticated outbound reach (reachability probes, sample requests without a credential, import by URL, the browser) is limited only by the fixed protections; reaching internal
  addresses is allowed by design and is the enterprise network's job to restrict.
- R-D3: the browser can navigate to private and intranet addresses (only the fixed protections apply); secure text is still typed only on the connection's approved start origin (D4).
- R-D4: a compromised Runner can request a lease for any same-tenant connection that uses the scope; the Broker issues it only for that connection's approved destination (CC-F15 class, was R-W3).
- R-D5 (rewritten in revision cycle 2, SE-D01, SE-D02, SE-D09 and SE-D10): a submitted, unapproved Draft can use its credential for Test and Discover only at a CURRENT approved destination of
  the scope (a connection's Active revision, archived connections included) once the scope was ever approved, or, before its first approval, at the destination of the earliest open claim.
  Archiving the Active connection does not free the scope (SE-D01; `RealBindingPolicyTests.Draft_AfterActiveConnectionArchived_ScopeBoundElsewhere`,
  `RealBindingPolicyTests.ArchivedConnection_LastActiveDestination_StillMatchesAndBinds`, `BrokerProbeHostBindingTests.ArchivedActiveConnection_SubmittedDraftElsewhere_DeniedScopeBoundElsewhere`).
  **SE-D09 closed:** cycle 1 merged earlier Pending claims into the matchable set, so on an approved scope a second Draft at evil was delivered because a first, refused Draft at evil was an
  earlier claim, and on a fresh scope claim a, claim b (refused), claim b again was delivered. Claims are now ignored once a scope was approved, and on a fresh scope only the earliest claim's
  destination counts (`RealBindingPolicyTests.ApprovedScope_TwoDraftsAtEvil_BothRefused`, `FreshScope_ThirdClaimAtRefusedSecondsDestination_Refused`,
  `FreshScope_TieAtEarliestTime_DifferentDestinations_BothRefused`; `BrokerProbeHostBindingTests.ApprovedScope_TwoSubmittedDraftsAtEvil_BothDeniedScopeBoundElsewhere`).
  **SE-D10 closed:** only current approved destinations match; a Superseded revision's destination is refused (`RealBindingPolicyTests.Draft_AtSupersededDestination_Refused_AtCurrentActiveAllowed`).
  The submission is visible to approvers and audited, and the Draft cannot run workflows.
- **Owner decision SE-D02 (2026-11-25): option (a)**, withdraw limited to the submitter or a tenant Admin (done). **Still open (follow-up SE-D14):** another maker can still SAVE the earliest Draft, which supersedes its submission (0054 trigger) and frees the claim; the save paths need the same submitter-or-Admin rule while a submission is Pending. Original exposure: before a scope's FIRST approval, the maker of the earliest submitted Draft on it can test the scope's credential at that Draft's own
  destination (their own host), without a second person. The exposure needs `connectors.manage` and a vault secret already stored under a scope no connection has had approved; it is audited
  (`broker.probe.granted` with revisionState Draft and hostPolicy Bound) and visible to approvers. Closing it means refusing every credential to a Draft until its first approval (a scope could
  then never be tested before approval), or requiring the scope's secret to be stored after the first approval. The owner decides; until then the earliest-claim rule stands.
  **SE-D12 (Security Engineer, cycle 2 re-review):** in practice "the maker of the earliest submitted Draft" means ANY `connectors.manage` holder: withdraw (`POST /api/v1/connections/submissions/{id}/withdraw`) and saving a Draft are open to every `connectors.manage` holder, so a maker can withdraw or supersede the earliest claim and make their own claim the earliest. Both steps are audited (`submission-withdrawn`, then `broker.probe.granted` Draft/Bound) and it works only before the scope’s first approval. Options for the owner: limit withdraw to the submitter or a tenant Admin, or refuse every credential to a Draft until the first approval. SE-D13 (low, follow-up): a Pending claim on an archived connection stays earliest and blocks other Drafts on a fresh scope (fail closed) until withdrawn.
- **Follow-ups deferred by the Security Architect (revision cycles 1 and 2):** SE-D07 (supersede triggers on the details tables), revoking writes on migration 0053's deprecated tables, and a
  first-refresh signal for `PlatformEndpointAddressRefresher` (an engine connecting before the first resolution completes sees only the literal endpoints). All are recorded in
  `docs/platform-status.md`.
- SE-D11 closed (revision cycle 2): `PlatformEndpointSet.IsPlatformAddress` compares every IPv4 candidate an IPv6 form may carry (`FixedDestinationProtections.UnwrapAll`: NAT64, local-use
  NAT64, IPv4-compatible, 6to4), so `[64:ff9b::a00:5]:5000` matches a platform endpoint at 10.0.0.5:5000 (`FixedProtectionsTests.PlatformAddresses_EmbeddedIpv4Forms`).
