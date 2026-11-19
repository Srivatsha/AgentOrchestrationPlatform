# Threat model: connector credentials (`build-connector-credentials`)

<!-- File: threat-model-connector-credentials.md. Full threat model and security review record for build-connector-credentials (Tier 10, owner decisions
     E1/E2 of 2026-11-18 and vault-secrets escalation E1): Credential Broker caller authentication, tenant-bound scopes and leases, the persisted lease
     record and reaper, secret delivery from the Broker to HttpApi connector calls, the run-less probe lease of a credentialed Test connection, fixed-parameter
     rule N1, and the shared platform audit component (audit.AuditEvents) used on the credential paths. Written by the Security Engineer during the
     mandatory review of branch feat/connector-credentials, d00d4763..c9f46221. Same format as threat-model-vault-secrets.md: threats per trust boundary
     (STRIDE), each with an id CC-nn and the code and test that close it, or a status; findings with severity, fix, status and OWASP mapping in section 5. -->

- **Status:** review record, 2026-11-18, branch `feat/connector-credentials` at `c9f46221` (four commits: `75db696b` Broker authentication, tenant binding,
  lease table and secret delivery; `c909a0f1` shared Audit component; `8179d80f` Runner secret delivery; `c9f46221` run-less probe lease). Verdict in
  section 7. Re-review needed for any change to a control below.
- **Inputs read:** `.claude/skills/build-connector-credentials/SKILL.md`; ADR 0001 (connector framework); ADR 0003 section 7 (VS-11); `docs/secrets.md`;
  `docs/audit.md`; `threat-model-vault-secrets.md`; spec section 11. Code: `BrokerAuthentication.cs`, `BrokerServiceAuthOptions.cs`, `CredentialEndpoints.cs`,
  Broker `Program.cs`, `CredentialBrokerService.cs`, `PolicyEvaluatorService.cs`, `ProbeCredentialBrokerService.cs`, `LeaseReaperService.cs`,
  `StoreBackedSecretBackend.cs`, `EfLeaseStore.cs`, `EfProbeTestReader.cs`, `EfServicePrincipalReader.cs`, `EfTenantCredentialQuotaReader.cs`,
  `BrokerAuditTrail.cs`, migrations `0049`, `0050`, `0051`; Runner `BrokerTokenHandler.cs`, `ServiceTokenIssuer.cs`, `DefinitionToolRuntime.cs`,
  `ConnectionTestWorker.cs`, Runner DI; Runtime `HttpCredentialBrokerClient.cs`; Toolkit `ConnectorCredential.cs`, `CredentialWire.cs`,
  `DefinitionRequestBuilder.cs`, `AuthPlacements.cs`, `ConnectorManifestValidator.cs`, `HttpDefinitionEngine.cs`, `ConnectionProbe.cs`, engine handler and
  egress policy; Audit `AuditSecretGuard.cs`, `AuditEventTypeCatalog.cs`, `AuditServices.cs` (writer, coalescer), `SqlAuditStore.cs`, `TrustedProxyList.cs`,
  `HttpCallerContext.cs`, `AuditEventsController.cs`; Platform API `Program.cs` and authentication changes; every csproj diff.
- **Evidence run (this review, database `AgentPlatformCreds`):** `AgentPlatform.CredentialBroker.Tests` 163 passed; `AgentPlatform.Audit.Tests` 69 passed;
  targeted Runner, Toolkit, Platform API (WebApiGateway) and Secrets architecture tests, counts in section 7. Two throwaway probe tests (deleted, not
  committed) confirmed CC-F03 (coalescing loses the suppressed count) and CC-F10 (Kelvin sign folds onto `k`), and that `.`, `_`, `..`, `/`, `%2f`, a
  leading hyphen and 41-character segments are refused before any vault call. Greps over `git diff d00d4763..HEAD`: no `Console.Write`, no `AddConsole`;
  no PEM block or long base64 outside test fixtures (fixtures hold obvious fakes such as `hunter2-Passw0rd`); no demo-lab key; every new package reference
  is a Microsoft first-party package (`JwtBearer` 8.0.10, `Microsoft.IdentityModel.Tokens` 7.1.2, `Microsoft.Data.SqlClient` 5.2.2, `Microsoft.Extensions.*`).
  No new third-party library.

## 1. Scope

In scope: the Broker's three routes and its authentication and authorization; tenant binding of scopes, roles, static names and leases; the lease
record, revoke and reaper; the probe lease; secret delivery in the Runner (run step and connection test), the HttpApi engine's placement and scrubbing;
N1; the audit component on the credential paths and its Admin read API; the Platform API's isolation from the Broker.

Out of scope: the vault adapters themselves (covered by `threat-model-vault-secrets.md`); the data engines' `database-login` placement (refused today);
the Console part of the chunk (deliverable 5; not in this branch); `build-platform-audit` (other components moving onto the audit store).

## 2. Assets

| Asset | Where it lives | Impact if disclosed or altered |
|---|---|---|
| C1 Customer connector credentials (static secret fields, dynamic vault leases) | vault (Broker prefix); Broker memory; lease response on the wire; Runner memory for one call; target request | access to the customer's system as the connection's identity |
| C2 Runner service-token private key | vault; Runner memory | mint Broker tokens for any tenant: lease any tenant's credential for a Running run |
| C3 Broker service tokens (Broker audience, 2 minute default, 5 minute cap) | Runner to Broker request header | lease or revoke for that token's tenant until expiry |
| C4 Lease records (`security.CredentialLeases`) | Broker database | revoke or hide outstanding leases; the backend lease id |
| C5 Audit trail (`audit.AuditEvents`, anchors, purge procedure) | each host's database; `logs/audit-*.jsonl` | repudiation, hiding an issuance, learning about other tenants |
| C6 Connection and tool configuration (base URL, auth placement, scope name, fixed parameters) | `connectors.*`, tools | direct a leased credential to an unintended host or parameter |
| C7 Service-account permissions (`tenancy.ServiceAccounts`, `ServiceAccountPermissions`) | database | grant a caller `svc.credentials.*` |

## 3. Actors and trust boundaries

Actors: the Runner (only legitimate Broker caller, service account `agent-runner`); a tenant user with `connectors.manage`; a `connectors.publish`
checker; a tenant Admin (`audit.read`); a network attacker inside the execution segment; a compromised Platform API (internet facing); a malicious or
compromised target API; the model (prompt-injected arguments); an operator or DBA.

- **TB1 Runner to Broker** (HTTP, Broker-audience service token, lease response carrying the secret).
- **TB2 Broker to vault** (adapters; role and static-name resolution).
- **TB3 Runner to target API** (credential placement, response scrubbing).
- **TB4 Platform API to audit read** (Admin route, tenant filter) and **Platform API to Broker** (must not exist).
- **TB5 Processes to logs, spans, metrics, exceptions, step output, artifacts, model context.**
- **TB6 Application role to the database** (append-only audit, lease table grants, purge procedure).
- **TB7 Authoring (Console, Platform API) to execution** (connection revisions and tests the Runner acts on).

## 4. STRIDE per trust boundary

### TB1 Runner to Broker

- **CC-01 S: unauthenticated or user caller.** Every route needs the JwtBearer scheme plus a `svc.*` policy; the fallback policy (`RequireAssertion(_ => false)`)
  denies anything undeclared, including unknown routes. Closed: `BrokerHostSecurityTests.Unauthenticated_Calls_Are401_OnBothRoutes`, `GarbageBearer_Is401`,
  `BadTokens_Are401_OnBothRoutes` (user-style HS256, HS256 with the Broker issuer and audience, `alg: none`, Platform API audience, wrong issuer, expired,
  lifetime too long, unknown kid, foreign key, not `token_use=service`, `sub` not equal to `client_id`); probe route `BrokerProbeLeaseTests.Authentication_AndPermission_AreEnforced`;
  unknown route `/not-a-route` answered 401 (seen in the Broker suite log). Swagger only in Development (schema only).
- **CC-02 S: algorithm confusion.** `ValidAlgorithms = {RS256, ES256}`, `RequireSignedTokens`, keys are `RsaSecurityKey`/`ECDsaSecurityKey` only (RSA 2048+,
  P-256), so an HS256 token keyed with the public key cannot verify. Closed (tests above).
- **CC-03 S: kid handling.** A kid that names no listed key resolves to no key (refused); a token with no kid is tried against the listed keys only. Closed.
- **CC-04 S: lifetime.** Expiry required, 30 s skew, not-before to expiry capped at `MaxTokenLifetimeSeconds` (300); the Runner mints per request with a
  2 minute lifetime (5 minute hard cap). Closed.
- **CC-05 S: replay.** `jti` is recorded in audit but not tracked: a captured token is replayable at the Broker until it expires (at most 5 minutes) for its
  tenant. **Decision: accepted** for this chunk because tokens are minted per request, audience-bound to the Broker, short-lived and only useful with
  network access to the Broker; it becomes acceptable only once TB1 is TLS (CC-F01). Follow-up: a bounded `jti` cache (lifetime-sized) in the Broker.
  Deferred, owner Backend Dev (CC-F14).
- **CC-06 S: key rotation.** The Broker holds only public keys (`ServicePublicKeySet`, primary and secondary), refreshed from its own secret store under
  `KeySetChangePolicy`; private or symmetric material in `ServiceAuth` stops the host. Closed: `BrokerStartupGuardTests` (6 tests).
- **CC-07 S: cross-service token reuse.** Broker audience differs from the Platform API's; start-up refuses the Platform API audience. The comparison is
  against the constant `agentplatform-platform-api-internal`, not the deployed value (CC-F12, Low).
- **CC-08 S: the `host` claim.** Stored as `CallerHostReported`, never used for a decision, optional. Closed: `BrokerAuditTests.HostClaim_IsRecordedAsReported_AndNeverTrusted`,
  `ServiceTokenHostClaimTests`.
- **CC-09 E: account and permission mapping.** `client_id` maps to an ACTIVE `tenancy.ServiceAccounts` row (exact-case re-check over a case-insensitive
  collation) holding the route's permission; any lookup error answers Unknown (403). Only `agent-runner` is granted `svc.credentials.lease`, `.revoke`,
  `.probe` (0049, 0051). Closed: `ValidToken_WithoutThePermission_Is403`, `PermissionRefusal_NamesTheServiceAccount`.
- **CC-10 T/S: tenant spoofing.** The tenant is the token's `tenant_id`, never the body; the policy evaluator compares it with the run's tenant FIRST,
  and the unknown and foreign run answers are one text. The Runner mints the token from the ambient `ServiceCallScope` set from the validated run
  context, and refuses a Broker call outside a scope. Closed: `CrossTenant_SameScopeName_NeverCrosses`, `ForeignRun_AndMissingRun_AreIndistinguishable`,
  `BrokerTokenHandlerTests`. Residual: the token binds a tenant, not a run, so a token for tenant T can lease for any Running run of T that declared the
  scope (accepted: the Runner is the only signer; CC-F15).
- **CC-11 I/S: transport.** The Runner's `CredentialBrokerBaseAddress` defaults to `http://localhost:8443`, the Broker binds plain HTTP, and **no start-up
  guard refuses a non-https, non-loopback Broker address** in either the Runner (`AgentRunnerInfrastructureServiceCollectionExtensions` line 130,
  `AgentRuntimeServiceCollectionExtensions` line 57) or the Broker host. The lease response now carries the secret and the request carries a replayable
  token. **Open, High (CC-F01).**
- **CC-12 D: Broker denial of service.** Per-call 15 s timeout and circuit breaker in the Runner; tenant hourly quota and probe cap at the Broker;
  pre-authentication requests are cheap except for the authentication-failure audit write, which is synchronous and takes the global chain lock (CC-F04).
- **CC-13 R: legacy request paths without a credential.** The Assets service Broker client mints no token; the Platform API composes it unreachable
  (`UnreachableCredentialBrokerClient`), and no other host composes it. Any caller that sends no token gets 401 (fail closed). Closed.

### TB2 Broker to vault

- **CC-14 T: role and static-name injectivity (VS-11 a, b, e).** Role `t<tenant 32 hex>_<target>_<scope>`; static name `credentials/<tenant>/<target>/<scope>`;
  target and scope each one `SecretName` segment `[a-z0-9-]`, at most 40, no `_`, `.`, `/`, so the split is unique. Closed: `StoreBackedBackendTenantTests`
  (`RoleName_IsInjective_OverTenantTargetAndScope`, `SameScopeName_InTwoTenants_GivesTwoRolesAndTwoStaticNames`, `UnsafeNames_AreRefused_WithNoVaultCall`),
  review probe. Residual: lower-casing happens before the ASCII check, so a non-ASCII letter that folds to ASCII (Kelvin sign U+212A to `k`) maps onto
  another scope of the SAME tenant (CC-F10, Low).
- **CC-15 E: cross-tenant lease.** Tenant comes from the token and is checked against the run; the vault name carries it. Closed (CC-10 tests,
  `DynamicPath_TwoTenants_SameScopeName_GetTheirOwnRoleAndCredential`, `StaticPath_DevelopmentStore_TwoTenants_SameScopeName_NeverShareASecret`,
  Runner `AnotherTenant_WithTheSameScopeName_GetsNoCredential`).
- **CC-16 T: TTL clamp (VS-11 c).** The Broker clamps the request to `MaxTtl` (default 1 h), the backend takes min(grant, request), the record's
  `ExpiresAt` is clamped again. The Vault role's own `default_ttl`/`max_ttl` must not exceed `MaxTtl`; this is documented (`docs/secrets.md`, Vault policy
  section) but not checked in code, so the backend backstop can outlive the Broker's view. Partially closed; operator rule (CC-F07).
- **CC-17 R: orphaned backend lease.** Issue happens before the record write. A failed record or audit write revokes the backend lease (VS-11 d closed:
  `RecordWriteReallyFails_IssuesNothing_RevokesTheBackendLease_AndStillAudits`, `AuditFailsAfterIssue_RevokesTheLease_AndClosesTheRealRecord`,
  `GrantWhoseAuditWriteFails_IsNotIssued`). A process crash between issue and record write, or a record failure whose cleanup revoke also fails, leaves a
  vault lease with no record; only the vault TTL ends it (CC-F07).
- **CC-18 E: static backends.** For Azure and Conjur the "lease" is a standing secret: revoke and TTL are Broker bookkeeping only, the value the Runner
  received stays valid until rotated. Least privilege in time exists only with dynamic (HashiCorp lease) backends. Deferred (CC-F06).

### Lease record, revoke and reaper (TB1, TB6)

- **CC-19 T: revoke forgery.** Revoke takes only the lease id; scope, backend id, tenant and owner client come from the record; a foreign tenant or client
  gets the same 404 as unknown. Closed: `Revoke_ByLeaseId_IgnoresForgedFields_AndIsIdempotent`, `Revoke_OfAnUnknownOrForeignLease_IsOneFixed404_AndChangesNothing`,
  `Revoke_ByOwner_Works_AndByForeignTenant_IsNotFound` (probe).
- **CC-20 T: record tampering.** `DENY DELETE` and `DENY UPDATE` on every column but `RevokedAt` for `app_role`. Closed: `ApplicationRole_CanOnlySetRevokedAt_OnALeaseRow`,
  `ApplicationRole_CanStillOnlySetRevokedAt_OnAProbeLease`. Residual: every host's login derives from `app_role`, so the internet-facing Platform API's
  login can set `RevokedAt` (hide a live lease from the reaper) and read `BackendLeaseId` (CC-F13).
- **CC-21 D: reaper crowding.** Oldest expiry first, batch 100, no lock (idempotent). A record whose backend revoke, legacy audit write or mark keeps
  failing is retried at the head of every sweep; more such records than the batch size starve newer expired leases. Note the order inside the loop:
  backend revoke, then the legacy audit row, then `MarkRevoked`, so a failing legacy audit write keeps an already-revoked lease at the head forever. Open,
  Medium (CC-F05).

### Probe lease (TB1, TB7)

- **CC-22 I: probe oracle.** Unknown, foreign, unclaimed, finished, discarded or scope-less test: one reason (`ProbeNotAvailable`) and one text. Closed:
  `ForeignTenantAndUnknownId_AreDeniedIdentically`, `UnclaimedFinishedOrScopelessRow_IsDeniedIdentically`.
- **CC-23 T: request-supplied scope or tenant.** The body is the test id only; target and scope come from the claimed test's revision (parameterized
  query). Closed: `RequestSuppliedTargetScopeAndTenant_AreIgnored`.
- **CC-24 D: probe abuse.** One unrevoked probe lease per test (filtered unique index), a 60 s TTL never above `MaxTtl`, 60 per tenant per hour, and probe
  leases count towards the tenant's hourly quota. Closed: `SecondRequest_IsDeniedWhileUnrevoked_AndAllowedAfterRevoke`, `ProbeCap_DeniesPastTheLimit`,
  `Quota_CountsRunGrantsToo`, `Ttl_IsTheProbeMaximum_ClampedToTheBrokerMaximum`, `Table_RequiresExactlyOneOwner_AndOneOpenProbeLeasePerTest`.
- **CC-25 No foreign key to `connectors.ConnectionTests`:** accepted. The 30-day test sweep deletes rows and the lease table is append-only; the Broker
  validates the row at request time (exists, Running, token tenant). Same rationale as `audit.AuditEvents.RunId`.
- **CC-26 E: maker-checker bypass through a Draft revision.** The probe is granted for a test on a **Draft** revision (`ProbeCredentialBrokerService`
  accepts `RevisionStatus` Draft or Active; `BrokerProbeLeaseTests.ClaimedRow_IsGranted_WithTheScopeFromTheRow` seeds a Draft). A Draft is authored by one
  person with `connectors.manage` and never reviewed; the worker sends the leased credential to the Draft's base URL. So one maker can make the Runner
  deliver the tenant's credential for any allowed scope to any host on the platform egress allow-list, without the `connectors.publish` checker that a
  run requires (runs use only Active revisions). Bounded by `AgentToolkit:AllowedHosts`, the port list and the SSRF connect callback. **Open, High
  (CC-F02); spec-level question escalated** (the brief does not say whether a credentialed test may run on an unreviewed revision).
  *Update 2026-11-19:* closed in revision 1 by option (a) (Active only). **Superseded by host binding** (`build-connection-wizard`, owner decision
  2026-11-19: a Draft may be tested with its credential): a Draft revision gets a probe lease only when its own host and port, read by the Broker
  from the revision row, are on the credential scope's allowed-hosts list, whose additions need a second person. See
  `docs/architecture/threat-models/connection-wizard.md` sections 5.1-5.3 and controls W1-W14.

### TB3 Runner to target API (secret delivery, N1)

- **CC-27 I: placement.** Header (by name, replacing a same-named header), query (added at send time, a same-named parameter dropped case-insensitively),
  Basic and Bearer (Authorization). The origin-checked, paged and logged URL never contains the credential. No redirects (`AllowAutoRedirect = false`),
  no proxy, no cookies, no trace propagation headers, SSRF connect callback on every connect. Closed: `ApiKeyHeader_SetsTheHeader_AndWinsOverAStaticOne`,
  `ApiKeyQuery_AddsTheParameter_AndDropsASameNamedOne`, Runner `ApiKeyHeader_IsDelivered_TheLeaseIsShortAndRevoked_AndTheDeliveryIsAudited`,
  `ApiKeyQuery_IsOnTheWireOnly`, `BasicAndBearer_SetTheAuthorizationHeader`, `RealLab_IsAuthenticatedWithTheBrokerLeasedKey`.
- **CC-28 I: cleartext target.** `Connectors:AllowInsecureHttp` is forced off only when the environment name is exactly `Production`; a staging
  environment that enables it sends credentials over http. Open, Low (CC-F11).
- **CC-29 E: N1 fixed parameters.** A fixed parameter on the credential's name (case-insensitive; Authorization for Basic and Bearer) is refused at tool
  definition and again at run time; names are the manifest's wire names (`ManifestParameter.Name`), so there is no alias; duplicate JSON keys of differing
  case are each checked; a non-object or unparsable fixed JSON is refused at run time. Query versus header: the check ignores location, which is stricter
  (a same-named header blocks a query placement). Encodings: names must equal an operation parameter name, and the credential always wins on the wire
  (header replaced, query parameter dropped), so a percent-encoded or differently cased duplicate cannot displace it. Closed: `FixedParameter_OnTheCredentialsName_IsRefused`,
  `N1_AFixedParameterOnTheCredentialsName_IsRefusedAtDefinition`. Note: with `auth.type = none` the run-time N1 check is skipped by design (nothing to
  protect); fixed parameters are still "not secret storage" (help text).
- **CC-30 E: model-supplied arguments.** Arguments cannot name the credential parameter to override it (credential wins); the credential never enters the
  arguments, the step input or the model context. Closed (CC-27 tests, `AnEchoedSecret_LeavesNoTraceAnywhere`).

### TB5 Logs, spans, step output, artifacts, exceptions, model context

- **CC-31 I: secret in output.** Records are scrubbed in the engine of every exact leased value of length 6+, its JSON-escaped (two encoders),
  backslash-escaped and URL-escaped forms, and the Basic header's base64; error text is scrubbed; a scrub that breaks the JSON drops the record content.
  Closed: `Scrubber_RemovesEveryFormOfTheValue`, `ScrubRecord_RemovesTheValueFromJson`, `AnEchoedSecret_LeavesNoTraceAnywhere`. **Limits (accepted,
  documented):** values shorter than 6 characters are not scrubbed; transformed echoes are not (case change, partial echo, `\uXXXX` escapes of ordinary
  letters, base64 of an API key, a hash); scrubbing is a backstop against a reflecting upstream, not a control against a malicious one (which already has
  the value). CC-F16.
- **CC-32 I: logs and exceptions.** Credentialed paths log exception type names only; the Broker and engine HttpClients have `RemoveAllLoggers`; NLog caps
  `System.Net.Http.HttpClient.*` at Info with `final`; HttpClient spans record the origin only (`OriginOnly`), ASP.NET spans drop the query. Wire records
  override `PrintMembers`; `ConnectorCredential`, `LeasedSecret`, `SecretFields` print redacted. Closed: `NoSecretEntersAnyAuditRowOrLog`,
  `Lease_Succeeds_WithTheSecretOnce_AndTheRecordMatches_AndNothingLeaks`, `SpansCarryOriginOnly`, `TheSecretFields_NeverPrint`, `Credential_IsRedactedInTextAndJson`.
- **CC-33 I: caching.** Every Broker response is `Cache-Control: no-store`, `Pragma: no-cache`. Closed.
- **CC-34 I: unnecessary disclosure.** The lease response still carries `BackendLeaseId` (the vault lease id) to the Runner, which no longer needs it
  (revoke is by Broker lease id). Open, Low (CC-F09).

### TB4 Audit and its read API

- **CC-35 I: secret in an audit row.** Per-event-type allow-list of attributes (kind, length); secret guard on attribute values and typed text columns
  (JWT, PEM, Bearer/Basic, AWS keys, connection strings, assignments, `sig=`, base64 40+, hex 32+, vault paths, configured fragments); caller-chosen scope
  names and paths are replaced by a marker so the denial is still recorded. Closed: `CatalogAndGuardTests` (refusal and guard tests),
  `NoSecretEntersAnyAuditRowOrLog`, `NoSecretValue_AppearsInAnyAuditRow` (probe). Limit: a short random key without an assignment shape passes the
  guard; the allow-list (no event ever takes a secret input) is the primary control.
- **CC-36 T: tampering and tail truncation.** Hash chain with a first-broken-row verifier (edit, middle delete, reorder, forged link: `ChainStoreTests`);
  `app_role` has SELECT and INSERT only (`ApplicationRole_IsAppendOnly`). Deleting the **newest** rows is not detectable by the chain alone; the per-row
  `audit.hash`/`audit.sequence` in the JSON-lines log is the independent copy and must be shipped off-host (deployment). A DBA can rewrite history.
  Accepted, documented in `docs/audit.md` section 5.
- **CC-37 S/R: forged audit rows.** Any `app_role` login can append a well-formed event claiming any `CalledService` (the chain proves order, not
  authorship). Deferred with CC-F13 (per-host logins).
- **CC-38 R: backdated events.** `AuditEvent.OccurredAt` is caller-settable; ordering is by sequence, so the chain is not affected, but a reader filtering by
  time can be misled. Low (CC-F17).
- **CC-39 D: global chain lock.** One chain per database, one append at a time (`sp_getapplock`, 10 s timeout). Grants require their audit write and fail
  closed on timeout, so lock contention is a denial of service on credential issuance. Throughput is documented ("a few hundred per second"), with a
  sharding path. Contributes to CC-F04.
- **CC-40 D/R: authentication-failure flood.** Coalesced per (exact source address, reason), 10 s window, 10,000 keys then one overflow key. Two defects:
  (a) the summary count is lost when a new occurrence for the key arrives after the window closed but before the flush (the update path replaces the
  window and discards its `Suppressed`); the flush runs once per window length, so under a sustained flood almost every count is lost (verified by
  probe; CC-F03, Medium); (b) keys are exact addresses, so an attacker with many addresses (an IPv6 /64) gets up to 10,000 immediate synchronous writes per
  window, each on the global chain lock (CC-F04, Medium).
- **CC-41 S: forwarded address.** `X-Forwarded-For` only from `Audit:TrustedProxies`, walked from the right, unparsable hop yields NULL; no forwarded-headers
  middleware rewrites `RemoteIpAddress`. Closed: `ProxyAndContextTests` (spoof, trusted, unparsable), `ForwardedFor_IsHonouredOnlyThroughATrustedProxy`.
- **CC-42 Purge.** `audit.PurgeOldEvents` is `EXECUTE AS OWNER`, executable only by `audit_purge_role` (`app_role` is not a member and has no EXECUTE),
  must run in a transaction, refuses a cutoff younger than 30 days, takes the chain lock, deletes only from the old end up to the first younger row,
  never the newest row, and records an anchor. Because rows are appended in sequence order, a backdated row cannot pull younger rows into a purge.
  Closed: `Procedure_EnforcesTheFloor_AndIsRestrictedToThePurgeRole`, `Purge_NeverRemovesTheNewestRow`, `Purge_RemovesOldEnd_WritesItsOwnEvent_AndVerifiesFromTheAnchor`,
  `AfterAPurge_TamperingIsStillDetected`.
- **CC-43 Personal data.** User id and persona names only; no email or display name. Closed by design (`docs/audit.md` section 4).
- **CC-44 I: audit read API tenant isolation.** User route with `audit.read` (Admin); service principals 403; tenant from the validated principal; the
  store always filters on it (null-tenant rows unreachable); every filter is a typed SQL parameter, lengths checked, page size clamped. Closed:
  `AuditEventsHttpTests` (`NoToken_Is401`, `NonAdminPersonas_Are403`, `ServicePrincipal_IsRefused_AndTheHostClaimIsTolerated`, `Admin_SeesOnlyTheirOwnTenant`,
  `Filters_Narrow_TheResult`, `Paging_Works_AndTheSizeIsClamped`, `ReadingTheLog_IsAudited_WithUserAndPersona`); code review of `SqlAuditStore.QueryAsync`.
  Residual: a tenant Admin sees platform-internal fields of their tenant's rows: `CalledMachine`, `CalledProcessId`, `CalledEndpoint` (internal address and
  port), internal `CallerIp`, `TokenId` (CC-F08, Low, owner decision). The Admin API reads the Platform API's database; Broker and Runner events live in
  their own databases when those are separate, so they are not visible there (shard read deferred).
- **CC-45 Platform API never calls the Broker.** Closed: `Secrets.Tests` `ArchitectureTests.PlatformApi_HasNoProjectReferenceToTheBroker`,
  `PlatformApi_HasNoBrokerClientOrBaseAddress`, `BrokerClientIsNotRegisteredForThePlatformApi`; this branch adds `ServiceAuth` and `Audit.*` references to
  the Platform API, none of which reference a Broker project.

### Repudiation summary

Every issue, denial, failure, revoke, reap and authentication failure at the Broker, and every delivery attempt at the Runner, is a row in
`audit.AuditEvents` (grants and deliveries are required writes: no row, no credential, nothing sent); the legacy `security.CredentialAuditLog` is still
written for run leases. Gaps: lost coalescing counts (CC-F03), forged rows by any `app_role` login (CC-F13), tail truncation without the external copy
(CC-36).

## 5. Findings

Severity: **Blocker** must not merge; **High** exploitable with a realistic precondition, blocking for Post-Completion approval; **Medium** exploitable
with a stronger precondition or a broken security property; **Low** hardening or documentation.

| ID | Severity | Finding | Fix | Status | OWASP |
|---|---|---|---|---|---|
| CC-F01 | High, blocking | No TLS requirement between Runner and Broker. `CredentialBrokerBaseAddress` is used as given (`AgentRunnerInfrastructureServiceCollectionExtensions.cs` line 130, `AgentRuntimeServiceCollectionExtensions.cs` line 57); the Broker binds `http://localhost:8443` and has no guard against a plain-HTTP non-loopback endpoint. With a misconfigured or default http address in a real network, the lease response (the secret) and a replayable 2 minute Broker token cross the network in clear; a spoofed Broker also receives a token valid at the real one. | Runner and Runtime: outside Development refuse at start-up a `CredentialBrokerBaseAddress` that is not https unless the host is loopback (same rule as `ProviderBaseAddress` and `SecretHttp.RequireSecureAddress`). Broker host: outside Development refuse any Kestrel endpoint that is plain http on a non-loopback address. Document mTLS (or a service mesh) as the production transport in `docs/secrets.md`/deployment notes. Tests for both guards. | Closed (5abffbd0): BrokerAddressGuard in AddAgentRunnerInfrastructureCore and AddAgentRuntime; BrokerListenerGuard in the Broker Program.cs. Tests BrokerAddressGuardTests, BrokerAddressRunnerGuardTests, BrokerFloodAndGuardTests.NonLoopbackPlainHttp_IsRefusedOutsideDevelopment, HttpsOrLoopbackHttp_IsAllowedOutsideDevelopment, AnyListener_IsAllowedInDevelopmentAndTest, TheHost_RefusesToStart_InProductionOnAPlainNonLoopbackEndpoint | A02, A05 |
| CC-F02 | High, blocking (spec question escalated) | Credentialed Test connection on a Draft revision bypasses maker-checker (CC-26). `ProbeCredentialBrokerService.RequestProbeAsync` accepts `RevisionStatus` Draft; `ConnectionTestWorker` sends the credential to the Draft's `BaseUrl`. One user with `connectors.manage` can deliver the tenant's credential for any allowed scope to any allow-listed host without a `connectors.publish` checker. | Pick one (owner): (a) lease only for Active revisions; a Draft is probed unauthenticated; or (b) allow a Draft only when its base URL origin and (target, scope) equal the connection's Active revision, else unauthenticated; or (c) require the requester of a credentialed Draft test to hold `connectors.publish` and not be the Draft's author (record the requester on the test row; the Broker checks it). Test: a Draft with a changed host or scope gets no lease. | Closed (5abffbd0), option (a): the probe lease is granted only for an Active revision; the Runner probes a Draft without a credential. Tests BrokerProbeServiceTests.NonActiveRevision_IsDenied_AndNothingIsIssued, BrokerProbeLeaseTests.UnclaimedFinishedOrScopelessRow_IsDeniedIdentically(DraftRevision), ConnectionTestCredentialTests.DraftRevision_IsProbedWithoutACredential. **Superseded 2026-11-19 by host binding** (`build-connection-wizard`): "Active, or Draft whose revision host is on the scope's bound allowed-hosts list"; Broker and Runner both decide through `ICredentialHostPolicy`; see `threat-models/connection-wizard.md` (5.1-5.3, W1-W14). The option (a) record above is kept as history. | A01, A04 |
| CC-F03 | Medium | Coalescing loses suppressed counts (CC-40 a). `AuditCoalescingWriter.AppendCoalescedAsync` (`AuditServices.cs` around line 484) replaces an expired window and drops its `Suppressed` count; `FlushAsync` runs once per window, so under a sustained flood the summary rows are almost never written. Verified by a throwaway test (25 failures, then one after the window and before the flush: no summary row). | In the update path, when the window expired, capture the old `Suppressed` and `Template` and write the summary row (outside the dictionary callback), then open the new window. Make the factory side-effect free (AddOrUpdate may run it more than once). Test as described. | Closed (5abffbd0): the old window's summary row is written before the new window opens, no side effect in a dictionary callback. Tests PurgeCoalesceSinkTests.Coalescing_SustainedFloodAcrossWindows_LosesNoSuppressedCount, Coalescing_ConcurrentAppendsAndFlushes_ConserveTheCount | A09 |
| CC-F04 | Medium | Pre-authentication flood can starve grants (CC-40 b, CC-39). Auth-failure audit writes are synchronous in `OnAuthenticationFailed`/`OnChallenge`, keyed by exact address (10,000 keys), each on the global chain lock; grants need the same lock (10 s) and fail closed. Needs network reach to the Broker. | Cap immediate auth-failure rows per window globally (for example 100; beyond that count only); coalesce IPv6 by /64; write auth failures through the background sink; add an ASP.NET Core rate limiter (built in, no new package) on the Broker for unauthenticated requests. | Closed (5abffbd0): global cap on immediate rows with one global summary, IPv6 grouped by /64, auth failures through a bounded drop-oldest background queue (AuthFailureAuditQueue), per-source failed-authentication rate limit (BrokerAuthFailureLimiter, System.Threading.RateLimiting). Tests BrokerFloodAndGuardTests.UnauthenticatedFlood_DoesNotStarveAGrant_AndTheChainStaysValid, SourceOverItsFailureBudget_Gets429_AndAValidTokenStillSucceeds, Ipv6AddressesOfOne64_ShareTheBudget, PurgeCoalesceSinkTests.Coalescing_GlobalCap_BoundsImmediateRows_AndSummarisesTheRest | A04, A09 |
| CC-F05 | Medium | Reaper head-of-line blocking (CC-21). After a successful backend revoke the reaper writes the legacy audit row before `MarkRevokedAsync`; if that write (or the mark) keeps failing, the record stays at the head of every sweep; more than `ReaperBatchSize` such records starve newer expired leases. | Mark revoked immediately after the backend revoke succeeds, then audit best effort; add an attempt count or next-attempt time (UPDATE allowed on a new column only) and order by it so failures back off; emit a metric for records past expiry. | Closed (5abffbd0): marked revoked right after the vault revoke, audit best effort afterwards; ReapAttempts and NextReapAt columns (migration 0049, only these and RevokedAt are updatable) give exponential back-off and attempts-first ordering. Tests LeaseReaperBackoffTests.MoreFailingRecordsThanTheBatch_DoNotStarveNewerExpiredLeases, AFailingAuditWrite_AfterTheRevoke_DoesNotLeaveTheRecordOutstanding | A04 |
| CC-F06 | Medium (design) | Static vault backends deliver a standing secret: revoke and TTL are Broker bookkeeping (CC-18). | Document in `docs/secrets.md` that time-bound least privilege needs a dynamic backend, and that static credentials must be rotated on a schedule; consider per-tenant rotation hooks later. | Deferred (owner: Security Architect) | A04 |
| CC-F07 | Low | Orphan window and TTL backstop (CC-16, CC-17): issue precedes the record; a crash, or a record failure whose cleanup revoke fails, leaves a vault lease with no record; the Vault role TTL rule is documentation only. | At start-up (HashiCorp), read each used role's `max_ttl` lazily on first issue and refuse a role whose `max_ttl` exceeds `MaxTtl`; or write a pending record before issuing. | Deferred (Backend Dev) | A04 |
| CC-F08 | Low | Tenant Admins see platform-internal topology in their audit rows (`CalledMachine`, `CalledProcessId`, `CalledEndpoint`, internal `CallerIp`, `TokenId`). | Owner decision: redact these for tenant Admins (keep them for a future platform-operator permission and in the SIEM file). | Open, owner decision | A01 |
| CC-F09 | Low | `BackendLeaseId` still returned to the Runner (`CredentialLeaseContract`). | Drop it from the contract and the Runner wire record. | Closed (5abffbd0): BackendLeaseId removed from the Broker contract, the Runtime and the Assets wire records and models (nothing used it). Test BrokerFloodAndGuardTests.LeaseResponse_HasNoBackendLeaseId | A01 |
| CC-F10 | Low | `StoreBackedSecretBackend.Segment` lower-cases with `ToLowerInvariant` before validating, so non-ASCII letters that fold to ASCII collide (Kelvin sign onto `k`), within one tenant only. Connection scope names are validated `^[a-z0-9][a-z0-9._-]{0,99}$` while the Broker accepts only `[a-z0-9-]{1,40}`: a saved scope with `.`, `_` or more than 40 characters always fails with a generic error. | Check `^[A-Za-z0-9-]+$` before lower-casing; align `CredentialPointerRule.IsValidScopeName` (and the registry list) with the Broker segment rule, or fail the connection save with a clear message. | Closed (5abffbd0): one rule, CredentialScopeNameRule (ASCII letters, digits, inner hyphens, 1 to 40), applied to connection revisions, tool versions and workflow promotion; Segment checks the raw text before lower-casing. The allowed-scope catalog has no write path in code (seeded by SQL), so a scope that fails the rule cannot be used even if listed. Tests CredentialScopeNameRuleTests, StoreBackedBackendTenantTests.UnsafeNames_AreRefused_WithNoVaultCall (Kelvin sign), ConnectionRulesTests.ScopeNameShape | A04 |
| CC-F11 | Low | Credential delivery over http in non-Production environments (`ConnectorEgressPolicy.Build` forces http off only for the exact name `Production`). | Refuse to apply a credential to an http URL unless the host is loopback (engine and probe), whatever the environment. | Closed (5abffbd0): plain http for connectors is honoured only in Development and Test (both the authoring policy and the Runner policy); loopback is not special-cased (loopback targets stay refused by the egress policy). Test ConnectorEgressPolicyEnvironmentTests | A02 |
| CC-F12 | Low | Broker audience guard compares with the constant Platform API audience, not the deployed one. | Also compare with a configured `ServiceAuth:PlatformApiAudience` when set; document. | Closed (5abffbd0): ServiceAuth:PlatformApiAudience (default the built-in constant), the Broker refuses both. Tests BrokerFloodAndGuardTests.AudienceGuard_UsesTheConfiguredPlatformApiAudience, TheHost_RefusesTheConfiguredPlatformApiAudience | A05 |
| CC-F13 | Low (deployment) | One `app_role` for every host: the Platform API's login can append audit rows as any service, set `RevokedAt` on leases and read `BackendLeaseId`. | Per-host database roles: only the Broker writes `security.CredentialLeases`; each host appends only its own audit rows (or a per-host chain). | Deferred (owner: DevOps Dev, with `build-platform-audit`) | A01, A08 |
| CC-F14 | Low | JWT replay within the token lifetime (CC-05). | Bounded `jti` cache in the Broker sized to the lifetime cap, after CC-F01. | Deferred (Backend Dev) | A07 |
| CC-F15 | Low | Broker token binds a tenant, not a run (CC-10). | Optional run claim checked against the request's run. | Deferred, accepted | A01 |
| CC-F16 | Low | Scrubber limits (CC-31). | Documented; no change. | Accepted | A09 |
| CC-F17 | Low | Caller-settable `OccurredAt` (CC-38). | Restrict to the background buffer (with a skew limit), or add a database-time column. | Deferred (with `build-platform-audit`) | A09 |
| CC-F18 | Low (docs) | `docs/secrets.md` still named static Broker credentials `credentials/<target>/<scope>` with no tenant and no migration note; `docs/platform-status.md` still says the Broker authenticates no caller and keeps no lease table; no `docs/implementation-log.md` entry yet. | `docs/secrets.md` corrected in this review (tenant-bound names, role shape, segment rule, move note). Status page and log at chunk landing. | Partly closed by the Security Engineer; rest open (Backend Dev) | n/a |

### VS-11 (ADR 0003 section 7) status

| Item | Status |
|---|---|
| (a) HashiCorp role ignored the target type | Closed: role `t<tenant>_<target>_<scope>` (`StoreBackedSecretBackend.RoleName`), tests in `StoreBackedBackendTenantTests` |
| (b) static names lower-cased with no tenant | Closed: `credentials/<tenant>/<target>/<scope>`; same-tenant Unicode folding residual is CC-F10 |
| (c) Vault role TTL above the Broker clamp | Partly closed: documented operator rule in `docs/secrets.md`; no code check (CC-F07) |
| (d) orphaned lease after an audit-write failure | Closed: revoke on record or audit failure; tests `AuditFailsAfterIssue_RevokesTheLease_AndClosesTheRealRecord`, `GrantWhoseAuditWriteFails_IsNotIssued` |
| (e) role only URL-escaped (`.`, `..`) | Closed: segment validation before any vault call; review probe |

### Deferred items carried from the part reports

| Item | Assessment |
|---|---|
| `ServiceAccountId` filled only in the Broker | Accepted; other hosts can set `AuditHttpItems.ServiceAccountId` when they authorize service principals (`build-platform-audit`). |
| No HTTP verify endpoint for the chain | Accepted (optional in the brief); `IAuditVerifier` from the host. |
| Shard read (one chain per database; Admin API reads only the Platform API's) | Deferred to `build-platform-audit`; note CC-44 residual. |
| `EfCredentialScopeAuthorizationReader` does not join the workflow's tenant | Mitigated: the run's tenant is checked against the token first, and the declaration is keyed by the run's own workflow version. Low, deferred. |
| JWT replay | CC-F14. |

## 6. Closed controls (summary with evidence)

| Control | Evidence |
|---|---|
| Every Broker route authenticated; user, alg-none, HS256, wrong audience/issuer, expired, over-long, unknown kid, foreign key refused | `BrokerHostSecurityTests` (401 and 403 tests), `BrokerProbeLeaseTests.Authentication_AndPermission_AreEnforced`, unknown route 401 |
| No private or symmetric material in the Broker | `BrokerStartupGuardTests` |
| Tenant from the token, checked against the run first; same scope name never crosses tenants | `CrossTenant_SameScopeName_NeverCrosses`, `StoreBackedBackendTenantTests`, Runner `AnotherTenant_WithTheSameScopeName_GetsNoCredential` |
| Record before response; failed record or audit issues nothing and revokes | `BrokerRealStoreTests`, `BrokerAuditTests.GrantWhoseAuditWriteFails_IsNotIssued`, probe `AuditWriteFailure_IssuesNoLease_AndClosesTheRecord` |
| Revoke by lease id only; foreign is a fixed 404 | `Revoke_ByLeaseId_IgnoresForgedFields_AndIsIdempotent`, `Revoke_OfAnUnknownOrForeignLease_IsOneFixed404_AndChangesNothing` |
| Lease revoked at step end on every path | `TheLease_IsRevokedOnCancel_AndARevokeFailureNeverFailsTheStep`, probe `FailedDeliveryAudit_SendsNothing_AndStillRevokes` |
| Secret never in logs, spans, audit, lease table, step output, artifacts | `NoSecretEntersAnyAuditRowOrLog`, `AnEchoedSecret_LeavesNoTraceAnywhere`, `SpansCarryOriginOnly`, `Lease_Succeeds_WithTheSecretOnce_AndTheRecordMatches_AndNothingLeaks` |
| Credentialed Test connection with generic results | `ConnectionTestCredentialTests` (5), `ConnectionProbeCredentialTests` (3) |
| N1 at definition and at run time | `FixedParameter_OnTheCredentialsName_IsRefused`, `N1_AFixedParameterOnTheCredentialsName_IsRefusedAtDefinition` |
| Audit append-only, chain verifiable, purge governed | `ChainStoreTests`, `PurgeCoalesceSinkTests` |
| Audit read API: Admin only, user only, own tenant only, parameterized | `AuditEventsHttpTests`, `SqlAuditStore.QueryAsync` review |
| Platform API never reaches the Broker | `Secrets.Tests` `ArchitectureTests` (3 Broker tests) |
| No new third-party package, no console logging, no committed key material | csproj and diff greps (header of this document) |

## 7. Review verdict

**Needs Revision.** Blocking: CC-F01 (TLS guard) and CC-F02 (Draft revision probe; spec question escalated). Fix this cycle if possible: CC-F03,
CC-F04, CC-F05. The rest are follow-ups or owner decisions as listed.

**Revision cycle 1 (Backend Dev, commit 5abffbd0):** CC-F01, CC-F02, CC-F03, CC-F04, CC-F05, CC-F09, CC-F10, CC-F11 and CC-F12 are closed (Status column). CC-F06, CC-F07, CC-F08 and CC-F13 to CC-F18 are untouched by design. The verdict stands until the re-review.

**2026-11-19, `build-connection-wizard` (Security Architect):** CC-F02's fix (a) is superseded by host binding per the owner decision that a
Draft connection may be tested with its credential. The controls that replace "Active only" (allowed hosts per credential scope with a two-person
rule on additions, the Broker deciding from the revision row, the Runner deciding before the lease and asserting the bound host at connect) are in
`docs/architecture/threat-models/connection-wizard.md`. CC-26 and the probe controls CC-22..CC-25 remain in force; re-review of the probe path is
part of that chunk's sign-off.

Tests run in this review (database `AgentPlatformCreds`, all passed): `AgentPlatform.CredentialBroker.Tests` 163; `AgentPlatform.Audit.Tests` 69;
`AgentPlatform.AgentRunner.Tests` filtered to the credential tests (ConnectorCredential*, ConnectionTestCredential*, ConnectionProbeCredential*,
ConnectorSecretDeliveryAudit*, BrokerTokenHandler*, ServiceTokenHostClaim*) 27; `AgentPlatform.AgentToolkit.Tests` filtered (ConnectorCredential,
FixedParam, Scrub) 19; `AgentPlatform.WebApiGateway.Tests` `AuditEventsHttpTests` 7; `AgentPlatform.Secrets.Tests` `ArchitectureTests` 7. Plus the two
throwaway probes named in the header (run, then deleted). The full AgentRunner suite was not run by this review (the Backend Dev and QA
Engineer own it before merge, per `CLAUDE.md`).
