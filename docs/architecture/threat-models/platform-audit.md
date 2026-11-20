# Threat note: platform-wide audit (`build-platform-audit`)

<!-- File: platform-audit.md. Threat note and design constraints for build-platform-audit: moving every security-sensitive action of the
     platform onto the shared audit component (src/Audit, IAuditWriter, audit.AuditEvents) built in build-connector-credentials, the Admin
     read API filters, the CSV export, the CC-F08 field visibility rule and the architecture test. Written by the Security Architect (audit) at
     pre-start, before any code; the builders implement against it and the Security Engineer reviews against it. Findings found in review are
     appended in section 8 as PA-Fnn. -->

- **Written:** 2026-11-19, pre-start, on `feat/platform-audit` from master `99e953c6` (last migration 0058).
- **Depth:** threat note (brief), plus the owner's CC-F08 visibility rule.
- **Source of truth:** the brief `.claude/skills/build-platform-audit/SKILL.md`, `docs/audit.md`, owner decisions of 2026-11-18 ("apply platformwide") and 2026-11-19 (CC-F08).

## 1. State at pre-start (verified on master `99e953c6`)

Already writing through `IAuditWriter` (do not rebuild, only cover by the architecture test):

| Area | Event types | Where |
|---|---|---|
| Credential Broker | `broker.lease.*`, `broker.probe.*`, `broker.auth.failed` (coalesced) | `CredentialBroker.Infrastructure/Audit/BrokerAuditTrail.cs` |
| Runner secret and connector paths | `runner.connector.secret-delivered`, `runner.connector.fetch-completed`, `runner.database.login-delivered` | `AgentRunner.Infrastructure/ExternalServices/*Audit.cs` |
| Browser engine (Runner) | `browser.session.opened/closed`, `browser.secure-text.used/refused`, `browser.file.uploaded`, `browser.download.stored`, `browser.outbound.refused` | `RunnerBrowserAudit.cs` |
| Platform secrets | `secrets.*` | `Audit.SecretsAdapter` |
| Connection wizard (Platform API) | `credentials.allowed-host.added/approved/removed`, `connectors.test.requested`, `connectors.discovery.requested`, `connectors.connection.submitted/approved/submission-withdrawn/tools-generated` | `PlatformApi/ConnectionWizardAudit.cs`, `RelationalWizardAudit.cs` |
| Audit itself | `audit.read`, `audit.purged` | `Audit.Api`, `Audit.Infrastructure` |

Not audited today (the gap this chunk closes): every 401 and 403 in the Platform API (including the Gateway route-policy 403s the wizard team left open), sign-in and tenant switch as seen by the platform, users, personas and persona assignments, projects and membership (including last-owner refusals), workflows (create, delete, save version, promotion request and decision, rollback, triggers), agents, tools, connectors, connections (legacy routes) and node types (create, publish maker and checker, archive, unarchive, promote to tenant), approvals (assignment, decision, reassignment, escalation), runs (start, cancel, run again, re-queue), assets (create, update, delete, secret reads), artifact downloads, LLM provider keys and model routing, secret-health views.

The Admin read API (`GET /api/v1/audit/events`) today returns `CalledMachine`, `CalledProcessId`, `CalledService`, `CalledServiceVersion`, `CalledEndpoint` and `TokenId` to tenant Admins: **this violates CC-F08 and must be fixed**. It has no `projectId` or `principalType` filter and no CSV export.

## 2. Assets

| Asset | Why it matters |
|---|---|
| The audit trail itself | The only tamper-evident answer to "who did what, from where". A missing row is as bad as a forged one. |
| Secrets, tokens, vault paths, key ids, LLM keys | Must never enter a row, an attribute, the hash payload, the CSV or the log line. |
| Platform topology (our machine names, process ids, versions, internal endpoints) | CC-F08: hidden from tenant Admins; kept in the store and the SIEM file for platform operators. |
| Tenant and project boundary | An Admin reads only their tenant; the CSV must not widen it. |
| Request latency and availability | Auditing a flood of 401s must not take the chain lock on the request thread or starve real writes. |

## 3. Trust boundaries

1. **Browser or service caller to the Platform API:** everything in the request is untrusted, including `X-Forwarded-For`, `User-Agent`, ids in the path and body, and free text (names, descriptions, comments, reasons).
2. **Authentication result to the audit context:** identity comes only from validated claims (existing `AuditCallerContext` rules); unauthenticated callers are `Anonymous`.
3. **Platform API to the audit store:** one SQL connection, the application role with `SELECT, INSERT` only.
4. **Audit store to the Admin reader and the CSV:** the projection to tenant Admins is the CC-F08 boundary.

## 4. Threats and required controls

| # | Threat | Required control | Test that proves it |
|---|---|---|---|
| T1 | A new or existing sensitive action skips the audit | `[Audited("event.type", ...)]` metadata on every security-sensitive controller action and minimal-API endpoint (`.WithMetadata(...)`), and `[NotAudited("reason")]` on every other mutating endpoint. **Architecture test** boots the Platform API test host, enumerates `EndpointDataSource` and fails when any POST, PUT, PATCH or DELETE endpoint has neither, when any listed sensitive GET (secret reads, artifact download, secret health, audit export, LLM key views) lacks `[Audited]`, or when an `[Audited]` event type is not registered in the catalog. A request-scoped tracker (decorating `IAuditWriter`) records what each request appended; after an `[Audited]` endpoint completes without appending one of its declared types, middleware writes a fallback row `platform.request.unaudited` (endpoint route template, status, outcome from the status) and logs an Error, so a forgotten call is visible, not silent. | Architecture test; a test that a deliberately unmarked test endpoint fails it; a test that the fallback row is written. |
| T2 | Denied actions leave no trace | Every 401 and 403 of the Platform API is audited: authentication failures (`OnChallenge`, reasons TokenMissing, TokenInvalid, TokenExpired, WrongAudience, ...) and authorization refusals (`CallerAuthorizationHandler`, Gateway route policies, user route called by a service principal and the reverse, missing permission). Use the existing `IAuditCoalescingWriter` (source group, reason, window) and the bounded background queue exactly as the Broker does: **never take the chain lock on the request thread for an unauthenticated request**. Domain refusals that the action itself decides (maker-checker, last-owner guard, project not reachable) are written by the action as `Denied` with a reason code. A project the caller cannot reach is audited as `Denied` (reason `PROJECT_NOT_ACCESSIBLE`) while the HTTP answer stays the identical 404. | 401 and 403 rows with reason codes; a flood test proving coalescing and the global cap; last-owner and maker-checker refusals each write one Denied row. |
| T3 | Secret or token in a row | Every new event type declares a closed attribute allow-list; never pass request bodies, free text, names, descriptions, comments or decision reasons as attributes (use ids, enum codes and lengths). LLM key events carry the provider and key **reference id** only (never the value, never a vault path, never a key id in the vault sense). Asset secret reads carry the asset id only. The existing `AuditSecretGuard` stays as is (fix call sites, never loosen it). | Extend the no-secrets scan to every new event type with secret-shaped inputs (set a key, an asset secret value, a hostile name). |
| T4 | Forged caller IP | Use the ambient HTTP caller context only (trusted-proxy handling already in `Audit.AspNetCore`). No component reads `X-Forwarded-For` itself. | Grep in review; one test that a spoofed header from an untrusted peer is NULL on a new event. |
| T5 | Audit failure handling | Follow `docs/audit.md` section 2. **Required (fail closed)**, written before the effect, failure = the action fails with 503 and nothing is applied or returned: secret reads (asset secrets), artifact downloads, LLM key set and replace, persona assignment, membership add and role change, service account permission changes, audit CSV export. Where the write happens before a lock, a later refusal writes a second Denied or Error row under the same id (the WA-F12 rule in `docs/audit.md`). **Best effort**, written after the effect, failure logged and counted (`audit.write.failed`) and the response unchanged: every other event and every denial. | One test per required class that an audit store failure means 503 and no effect; one test that a best-effort failure leaves the action applied. |
| T6 | CC-F08: tenant Admin learns platform topology | Tenant Admin projection (API, CSV, any future screen) **omits** `CalledMachine`, `CalledProcessId`, `CalledService`, `CalledServiceVersion`, `CalledEndpoint` and `TokenId`. It **keeps** caller identity (principal type, user id, service account id, client id, persona at time), `CallerIp`, `ForwardedFor`, `UserAgent`, and `CallerHostReported` for service callers (brief wording). The fields stay in the store and in the SIEM file. No operator HTTP route is built (no operator principal exists); operators use `IAuditReader` and the SIEM file. Implement as a separate DTO without the fields (not nulling at serialization time), so a future field cannot leak by default. | A test that a tenant Admin's JSON and CSV contain none of the omitted field names or values (seed a row with a known machine name and assert the string is absent from both bodies). |
| T7 | CSV export widens access or injects formulas | Same permission (`audit.read`, Admin), same server-side tenant filter, same filters; row cap (10,000, stated in the response header); the export is itself audited (`audit.exported`, row count and filter codes, required write). Every cell starting with `=`, `+`, `-`, `@`, tab or CR is prefixed with `'`; values are quoted and quotes doubled. | Formula-injection test with a hostile user agent; cross-tenant test; cap test. |
| T8 | Flood of audited mutating calls fills the table or slows grants | Mutating routes are already permission-gated; only 401/403 are coalesced. Note the single-chain throughput limit in `docs/audit.md` (a few hundred events per second). | None beyond T2. |
| T9 | Personal data in an append-only table | User id and persona names only; never an email, display name, project name, workflow name or comment. | No-secrets/personal-data scan of a new event set with a known email and display name. |
| T10 | Orchestration replay writes duplicate audit rows | Runner-side events (approval assignment, escalation) are written from **activities**, never from orchestration code, and must be idempotent by business id where replay can repeat the activity (document the duplicates that can remain). | The existing AgentRunner replay suite stays green; one test that a replayed assignment does not write a second row, or a documented reason why it can. |
| T11 | Legacy tables diverge from the new trail | Decision: **bridge by dual write** for `security.CredentialAuditLog` (unchanged), `artifacts.ArtifactAccessLog` (kept, plus `artifacts.artifact.downloaded`) and `registry.PromotionHistory` (domain history, kept, plus promotion events). No reader breaks; `docs/audit.md` documents that `audit.AuditEvents` is the audit authority and the others are domain views. | Existing readers' tests stay green. |
| T12 | ADR 0005 machines | Not built. `docs/audit.md` notes that tenant-registered machine names will be tenant-visible (they belong to the tenant) while platform hosts stay hidden under CC-F08. | Doc review. |

## 5. Sign-in, sign-out and tenant switch

Keycloak issues and refreshes tokens; the platform does not see a sign-in or a sign-out directly. Build what the platform observes:
`auth.session.first-seen` once per (user, token `jti`) on the first authenticated user request (coalesced, best effort), 401s with reason
TokenExpired for refresh failures, and the tenant switch through whatever endpoint performs it (if the switch is purely client-side,
audit the first request under the new tenant via the same first-seen row, which carries the tenant). Sign-out has no backend endpoint:
document it as a Keycloak event (its own event log), not built here. Dev-only routes (`/api/v1/dev-auth`) are marked `[NotAudited("dev only")]`
unless they mint tokens, in which case they are audited.

## 6. Scope decisions

- **No Console view** in this chunk (API, CSV and docs only); the audit viewer screen stays a follow-up. The AP milestone freezes breadth.
- **Hosts:** Platform API (all user and `/internal/v1` routes, plus its background services: trigger scheduler, SLA escalations) and the Runner worker (approval assignment from activities). The Broker is already complete.
- **Migrations:** only if needed (for example an index on `audit.AuditEvents (TenantId, ProjectId, OccurredAtUtc)`); numbered from 0059, provisional, renumbered at merge (the email intake chunk may also take 0059+).

## 7. Residual risks (accepted)

- A privileged DBA can still rewrite history (unchanged; mitigated by the SIEM copy).
- Coalesced 401/403 rows lose per-request detail inside a window (count kept).
- `CallerHostReported` is unverified and, for platform Runners today, names a platform host; shown to tenant Admins because the brief says so (owner question Q1 in section 9).

## 8. Findings (review)

Security Engineer review of `feat/platform-audit` at `92083e14` (base `99e953c6`), 2026-11-20. Verdict: **blocking findings** (PA-F01).
Probes ran against the real Platform API test host on the review database with temporary probe tests that were not committed.

| # | Severity | Where | Finding | Fix | Test that proves the fix |
|---|---|---|---|---|---|
| PA-F01 | **Blocking** | `EndpointAudit.cs` `RequestAuditMiddleware.WriteDeclaredAsync` (line 853 on), `WebhookEndpoints.cs:35`, `DevAuthController.cs:67-73` | An anonymous caller who reaches an `[Audited]` route gets an inline, uncoalesced, chained write on the request thread, which T2 and CC-F04 forbid. Webhook: any GUID with a wrong secret answers 401 after the capture filter has run. Probe: 25 anonymous calls wrote 25 immediate `workflows.trigger.webhook-fired` Denied `UNAUTHENTICATED` rows with a NULL tenant. Dev token: outside Development the route is still mapped, anonymous and audited, and answers 404 after it is reached, so every anonymous POST writes an `auth.dev-token.issued` row inline, with the `userId`/`tenantId` the caller chose taken from the body. A flood takes the chain lock that required writes need, and the table grows without limit. | For a declared record whose caller is `Anonymous`, enqueue it through `IAuditDeferredQueue`, keyed by source group, event type, reason and route template, and never write it inline. A disabled dev route writes nothing: set `Handled` before `NotFound()`, or do not map the controller outside Development. | Flood test: 200 anonymous wrong-secret webhook calls give at most the cap of immediate rows plus a summary with `suppressedCount`. A store spy proves that no anonymous append runs on a request thread. A Production-environment host with the issuer off writes no `auth.dev-token.issued` row. |
| PA-F02 | Medium | `EndpointAudit.cs` `RouteOf` (lines 1008-1018); `HttpCallerContext.cs` `CalledEndpoint` | When no endpoint matched (the tenant-resolution 401 for any path), the raw request path is stored in the loggable `route` attribute, so it also reaches the SIEM line. The path is also part of the coalescing key. Probe: `GET /api/v1/zz-{i}/alice.smith@example.com/...` wrote 5 rows, each holding the e-mail address, one key per path. Attacker free text and personal data reach an append-only table (T3, T9), and only the global cap bounds a varied-path flood. | Use a fixed marker (`[unmatched]`) for the attribute and the key when no endpoint matched, and for `CalledEndpoint`. | Two different unmatched paths coalesce into one key, and no row contains the path text. |
| PA-F03 | Medium | `AuditedAttribute.Required` (documentation only); `WriteDeclaredAsync` | Nothing detects a `Required = true` action that forgets `RequireAuditAsync`. The middleware then writes Granted best effort AFTER the effect, so a required class silently becomes best effort. This is exactly the "action forgot the call" case that T1 meant. | In `WriteDeclaredAsync`, when `Required && !PreWritten && status < 400`, log an Error and write the record with reason `REQUIRED_NOT_PREWRITTEN` (or the unaudited fallback with `declaredType`). | Run the T5 failing-store test over every `Required = true` endpoint read from `EndpointDataSource`, not a hand-written list: each must answer 503 and apply nothing. |
| PA-F04 | Medium (follow-up only with owner sign-off) | `AgentRunner.Infrastructure/ExternalServices/SqlAssetValueSource.cs`; `docs/audit.md` 6b | T5's required class "secret reads (asset secrets)" is not built. The only path that reads a secret asset value, the Runner binding it into a run, writes no audit record. The deviation is documented as a follow-up. | Add `runner.asset.secret-bound` (asset digest or id, run id, node id; never the value), written from the activity before the value is handed over, as required, mirroring `runner.connector.secret-delivered`. | With the store failing, a secret asset binding fails the step and delivers no value. With the store working, one row per binding. |
| PA-F05 | Medium | `AuditDeferredQueue` (drop-oldest, capacity 1000) and coalescer global cap (100 per 10 s) shared by every deferred row | `access.session.first-seen` (the only sign-in evidence) and legitimate users' 401/403 rows share the buffer and the global cap with anonymous floods. A cheap anonymous flood evicts them or folds them into a `GlobalCapExceeded` summary that has no identity. | Give authenticated callers a separate budget (their own queue or cap), or exempt `access.session.first-seen` from the global cap. | Flood with 2,000 anonymous 401s, then make one authenticated first request: its first-seen row is present. |
| PA-F06 | Low | `RequestAuditMiddleware.InvokeAsync` (lines 814-833) | A client-caused minimal-API binding failure is misclassified. Probe: malformed JSON to `POST /api/v1/workflows` answered 400 but was recorded as Error `UNHANDLED_EXCEPTION`, because the host throws `BadHttpRequestException` in Development. In Production nothing is thrown and the filter never runs, so the request writes `platform.request.unaudited` and logs an Error, a false T1 alarm. | Map `BadHttpRequestException` to its status code (Denied, `VALIDATION_FAILED`). An unreached declared endpoint that answers 4xx writes its declared event as Denied; keep the fallback for unreached 2xx and 5xx only. | A malformed body gives a declared Denied `VALIDATION_FAILED` row, no unaudited row and no Error log. |
| PA-F07 | Low | `EndpointAuditEventBuilder.Lookup`/`PropertyOf` (lines 574-644); `AuditEventsController.Export` | Argument harvesting reflects over every `AgentPlatform.*` argument, including injected services (minimal-API service parameters, MVC `[FromServices]`), and calls their getters when a name matches. Typed columns come from client-supplied DTOs. For example, `audit.exported` gets `ProjectId`/`RunId` from the export FILTER, which makes an export look like a project or run event. | Harvest only parameters bound from the route, query or body (use the endpoint's parameter metadata). Set the export's typed columns explicitly. | An export filtered by `projectId` has a NULL `ProjectId` and `filterProjectId` set. |
| PA-F08 | Low | `ResolveAttribute` facts branch (lines 554-558); `AuditEventsController.Export` facts | Fact text is only truncated and never checked as identifier-safe. `filterCategory` and `filterEventType` are free text from the caller's query (the old `audit.read` does the same), so text other than a secret, such as an e-mail address, can reach a row. | Apply the identifier-safe check to fact text, or validate those filters as `[a-z0-9.-]`. | An export with `eventType=alice@example.com` gives 400, or a row holding `invalid`. |
| PA-F09 | Low | `GatewayAuditEventTypes` `nameSha256` (loggable) | Asset names are stored as unsalted SHA-256, which a dictionary reverses for low-entropy names (the value also goes to the SIEM line). Names are not secrets and Admins can list them anyway. | Accept, or use a keyed HMAC or the asset id. | n/a |
| PA-F10 | Info | Webhook and anonymous rows | `TenantId` is NULL, so a tenant Admin never sees even Granted webhook fires of their own triggers. | Once the secret is proven, set the event's `TenantId` from the trigger. | A Granted webhook row carries the trigger's tenant. |
| PA-F11 | Info | `EndpointAuditEventBuilder.BuildAsync` persona lookup | For best-effort rows, `PersonaAtTime` is resolved after the effect, so a self-revoke shows the state after the change. | Resolve the persona before the action runs (in the capture filter). | n/a |
| PA-F12 | Info | `WriteDeclaredAsync` with `AuditFailed` | A failed required write leaves no trace in the trail. It is logged only. | Queue a deferred Error `AUDIT_WRITE_FAILED` row as best effort. | n/a |

**Status after revision cycle 1** (Backend Dev (audit), 2026-11-20; fixes in `a838605e` and `287aea14`, tests in `71a81af4`; the Security Engineer's
text above is unchanged):

| # | Status | Fix | Test |
|---|---|---|---|
| PA-F01 | Fixed in `a838605e` (+ `287aea14`: `suppressedCount` allowed on every type, so a coalesced declared record's summary row is accepted) | Every record of an Anonymous caller (declared, fallback, exception) goes through `IAuditDeferredQueue`, keyed by source group, event type, outcome, reason and route template; a disabled dev route (token and tenant switch) sets `Handled` before `NotFound()` | `PlatformAuditReviewFixesTests.AnonymousWebhookFlood_IsCoalesced_AndNeverWrittenOnTheRequestThread` (200 calls: at most the cap of immediate rows, a summary with `suppressedCount`, total 200; `RecordingAuditStore` proves no anonymous append on a request thread); `ProductionHost_DisabledDevRoutes_WriteNoRows` |
| PA-F02 | Fixed in `a838605e` | `[unmatched]` for the route attribute, the coalescing key and `CalledEndpoint` | `UnmatchedPaths_CoalesceIntoOneKey_AndNoRowHoldsThePath`; `ProxyAndContextTests.CalledSide_IsThisProcess_AndTheEndpointHasNoQuery` |
| PA-F03 | Fixed in `a838605e` | `Required && !PreWritten && status < 400`: Error log and reason `REQUIRED_NOT_PREWRITTEN` | `ArtifactRoutesHttpTests.EveryRequiredEndpoint_Answers503_AndAppliesNothing_WhenItsRecordCannotBeWritten` (every `Required` endpoint from `EndpointDataSource`, `llm.project-key.set` included; a route without a scenario fails the test); `RequestAuditPipelineTests.RequiredEndpoint_WithoutItsPreWrite_IsRecordedAsRequiredNotPrewritten` |
| PA-F04 | Fixed in `a838605e` (built now, Architect decision) | `runner.asset.secret-bound` (tenant, run, asset id) written by `SqlAssetValueSource` through `IAssetSecretBindingAudit` before a secret value is returned; failure throws, the activity fails, no node gets the value. No node id: the binding is one run-level snapshot | `AssetSecretBindingAuditTests` (real DTF, the Runner's audit composition): one row on success; store failure means no value delivered and no row |
| PA-F05 | Fixed in `a838605e` | Two lanes in `AuditDeferredQueue`: anonymous (shared coalescer, global cap) and authenticated (own buffer `AuthenticatedBufferCapacity`, own coalescer and cap `AuthenticatedCoalesceMaxImmediatePerWindow`) | `AnonymousFlood_DoesNotEvict_AnAuthenticatedFirstSeenRow` (2,000 anonymous 401s); `DeferredQueueAndSessionCacheTests` |
| PA-F06 | Fixed in `a838605e` | `BadHttpRequestException` mapped to its status; an unreached declared route answering 4xx writes the declared event as Denied; fallback only for unreached 2xx and 5xx | `MalformedJson_ToAnAuditedMinimalApi_IsOneDeniedDeclaredRow` (Development host, exception path); `RequestAuditPipelineTests.MalformedBody_IsDeniedDeclared_AndInjectedServicesAreNeverHarvested` (Production host, no exception) |
| PA-F07 | Fixed in `a838605e` | MVC: only Path, Query, Body, Form and ModelBinding parameters; minimal APIs: a harvest mask built by an endpoint filter factory (no `[FromServices]`, headers, special types or DI services); export typed columns withheld | `Export_TypedColumnsAreExplicit_AndFreeTextFiltersAreNotRecorded` (NULL `ProjectId` and `RunId`); `MalformedBody_IsDeniedDeclared_AndInjectedServicesAreNeverHarvested` |
| PA-F08 | Fixed in `a838605e` | Fact text identifier-checked and guarded (`invalid` otherwise); `audit.read` filters the same way | `Export_TypedColumnsAreExplicit_AndFreeTextFiltersAreNotRecorded` (`eventType=alice@example.com` recorded as `invalid`) |
| PA-F09 | Fixed in `a838605e` | Asset id (`assetId`) wherever an asset exists; the name digest only for a write refused before any asset exists; documented in `docs/audit.md` 6a | `PlatformAuditHttpTests.NoSecretOrPersonalData_ReachesTheNewRows`; `RefusedAssetCreate_WithoutAnId_RecordsTheNameDigest` |
| PA-F10 | Fixed in `a838605e` | After the secret is proven the webhook sets the `tenantId` and `workflowId` facts from the trigger (server-side); only a fact sets the event tenant | `PlatformAuditSuccessPathHttpTests.Workflows_EachSuccessfulAction_WritesOneGrantedRow` (Granted fire carries the tenant; the wrong-secret row has none) |
| PA-F11 | Documented (no code), `docs/audit.md` 6a | Best-effort rows resolve the persona after the action | n/a |
| PA-F12 | Fixed in `a838605e` | A failed required write queues a deferred Error row `AUDIT_WRITE_FAILED` of the declared type (best effort, coalesced per type and principal) | `EveryRequiredEndpoint_Answers503_AndAppliesNothing_WhenItsRecordCannotBeWritten` (one `AUDIT_WRITE_FAILED` row per Required type) |

Checked and clean:
- **Secrets and personal data:** enum values only from real enum instances; string arguments and results never taken; route text only when identifier-safe and passing the guard; problem codes normalized and guarded; writer guard on every text attribute and typed text column.
- **Required writes:** written before persona assignment, member add and role change, both LLM key sets, artifact bytes and the CSV body; 503 and nothing applied; Granted then Denied pairs (last owner).
- **Authentication and authorization:** 401/403 reasons are fixed codes, never caller input.
- **CC-F08:** separate DTO; JSON and CSV carry no `Called*` or `TokenId`; tenant filter server-side.
- **CSV and pipeline:** formula prefix covers `= + - @` TAB CR; architecture test covers controllers, minimal APIs and `/internal/v1`.
- **Unchanged:** trusted-proxy handling; no migrations and append-only permissions unchanged; the hash chain verifies over the new rows (each row's hash covers its own stored `CalledEndpoint`); 404 masking unchanged.

Deviations accepted:
- **Middleware write in place of per-action calls plus a tracker:** a reached audited route cannot forget, which is stronger; PA-F03 covers the required class.
- **Fallback only when the route is not reached:** accepted together with PA-F06.
- **Routes that do not exist yet:** service-account permissions, approval reassignment and promote to tenant have no routes; the architecture test forces a declaration when they are added.
- **Approval assignment:** duplicates under replay documented (the route is idempotent per run and node).
- **Dev routes audited** rather than `[NotAudited]`: accepted, subject to PA-F01.
- **`CalledEndpoint` as the route template:** accepted.
- **No Console view:** accepted.

Conditional:
- **Asset secret reads (PA-F04):** acceptable only as a tracked ledger follow-up with owner sign-off. (Superseded: built in revision cycle 1, see the status table.)

### Re-review 1

Security Engineer re-review of `89bb4e94` (diff `92083e14..89bb4e94`), 2026-11-20. Verdict: **clear** (no blocking findings). PA-F01 to PA-F10 and
PA-F12 are closed; PA-F11 is accepted as documented. New findings PA-F13 to PA-F16 are hardening or documentation items and can be follow-ups.

| # | Verdict | Evidence |
|---|---|---|
| PA-F01 | Closed | `RequestAuditMiddleware.WriteOrQueueAsync`: an Anonymous caller's declared, fallback, `BadHttpRequestException` and exception records are all enqueued (key `anonymous|source group|type|outcome|reason|route template`); only a validated identity appends inline. Dev token and tenant switch set `Handled` before `NotFound()`. `suppressedCount` on every type (`287aea14`) does not weaken the allow-list: it is accepted only as an Integer, and `EndpointAuditEventBuilder.BuildAsync` skips the name, so no route, body or fact value can fill it; only server code (the coalescer) sets it. |
| PA-F02 | Closed | `RouteOf` and `CalledEndpoint` use `[unmatched]`; the raw-path branch is gone. |
| PA-F03 | Closed | `Required && !PreWritten && status < 400` logs an Error and writes `REQUIRED_NOT_PREWRITTEN`; the fail-closed test enumerates `EndpointDataSource` and fails on a Required route without a scenario. Every Required route is authenticated, so no anonymous caller can reach an inline required write. |
| PA-F04 | Closed | `SqlAssetValueSource.ResolveForRunAsync` appends `runner.asset.secret-bound` for every winning secret Text asset before returning; an append failure throws, the activity fails and `WorkflowOrchestration` ends the run before `WalkAsync`. `IAssetReader` (the only other value reader) has no consumer in any host. No node id: accepted, since the lookup is one snapshot before any node runs, so a node id would be wrong. Replay: the run id is derived inside the activity, so no orchestration input or step changed and no versioning is needed; DTF replay reuses the recorded result, and only a re-executed activity writes a second row (over-recording, the safe direction). See PA-F15. |
| PA-F05 | Closed | Two lanes (`AuditDeferredLanes.IsAnonymous`), separate capacities, coalescers and caps. An anonymous event can reach the authenticated lane only with a tenant, and only the webhook sets a `tenantId` fact, after the secret is proven. |
| PA-F06 | Closed | `BadHttpRequestException` mapped to its status; an unreached declared 4xx is the declared Denied event; the fallback is for 2xx/5xx only. |
| PA-F07 | Closed | MVC binding-source filter; minimal-API `HarvestMask` (attributes, special types, `IServiceProviderIsService`); export `Withhold`. String arguments are still never harvested (`IsScalarType`: Guid, int, long, bool, enum). |
| PA-F08 | Closed | Fact text goes through `IdentifierSafe` and the guard; `audit.read` uses `SafeFilterText`, and its filters are exact-match, so a guard refusal there cannot hide a read that returned rows. |
| PA-F09 | Closed | `assetId` wherever an asset exists; the digest only for a refused create. |
| PA-F10 | Closed | `NoteProvenTenantAsync` runs only after the secret check and derives tenant and workflow from the trigger server-side; `BuildAsync` takes the tenant only from that fact (the only `Set("tenantId")` in `src`). |
| PA-F11 | Accepted | Documented in `docs/audit.md` 6a. |
| PA-F12 | Closed | `QueueAuditWriteFailedAsync` queues an Error `AUDIT_WRITE_FAILED` row to the authenticated lane. |

New findings:

| # | Severity | Where | Finding | Fix | Test |
|---|---|---|---|---|---|
| PA-F13 | Low (hardening) | `AuditSecretGuard.Patterns` | The guard has no rule for LLM provider key prefixes. The only path for caller-chosen text into a row is a route value, or a fact echoing one, that is identifier-safe (`^[A-Za-z0-9._:-]+$`) and within the attribute's MaxLength (`routeKey` 100, `providerId` 64). Body strings are never harvested, and key set routes take the key in the body. Real formats checked: OpenAI `sk-proj-`/`sk-svcacct-`/`sk-admin-` (over 100 characters, usually holding `_`) and Anthropic `sk-ant-api03-` (about 108 characters) become `invalid`; legacy `sk-` plus 48 characters, Cohere and xAI hit `LongBase64Run`; Azure and hex keys hit `LongHexRun`; `gsk_` and `hf_` fail the identifier check. Not covered: Mistral-style 32-character alphanumeric keys, Google `AIza` keys (39 characters, often without `_`) and short `sk-` values are recorded verbatim, and are loggable (the SIEM line), if a caller types one into the URL segment of an audited route (for example `PUT /api/v1/llm/routes/Alias/{routeKey}` or `.../provider-keys/{providerId}`). No platform flow puts a key in a URL, and such a URL already reaches proxy logs, so this is not blocking. | Add a `ProviderApiKey` rule (tightening, allowed): `(?<![A-Za-z0-9])(?:sk-[A-Za-z0-9_-]{16,}|AIza[0-9A-Za-z_-]{30,}|gsk_[A-Za-z0-9]{20,}|xai-[A-Za-z0-9]{20,}|hf_[A-Za-z0-9]{20,})`. | Restore the short input (`sk-proj-` plus 24 characters) in `NoSecretOrPersonalData_ReachesTheNewRows` and assert `"routeKey":"invalid"`; add guard unit cases per prefix. |
| PA-F14 | Info (documentation) | `EndpointAudit.cs:896` (`//// <summary>` on `RequestAuditMiddleware`) and `:1238` (`// <summary>` on `RequestAuditExtensions`) | Two class doc comments were broken in `a838605e` (they were `///`), so they are no longer XML documentation. | Restore `///`. | n/a |
| PA-F15 | Low (hardening) | `AgentRunnerInfrastructureServiceCollectionExtensions.cs:119-123` | `SqlAssetValueSource` gets the audit port through `GetService` (optional). A host that composes the Runner infrastructure without `AddRunnerAuditing` hands out secret values unaudited: it fails open through composition. The Worker (`Program.cs:52`) does register it, so nothing is exposed today. `AssetSecretBindingAuditTests` build the source by hand, so they do not prove the Worker wiring. | Use `GetRequiredService` outside tests, or fail at startup when the port is missing. | A composition test over the Worker's registrations asserts that the resolved `IAssetValueSource` holds a non-null audit port. |
| PA-F16 | Info | `WriteOrQueueAsync` (proven webhook), authenticated lane | A proven webhook fire's Granted row is now deferred and lossy (authenticated lane: drop-oldest at 1,000, cap 500 per window), where before it was inline. This follows T2 (the principal is still Anonymous). Separately, an authenticated caller who floods their own 401/403 rows can evict other callers' first-seen rows from the authenticated lane; the flooder is identified in their own rows. | Accept, or write a proven fire inline (the secret is proven). Optionally key the authenticated lane per principal. | n/a |

Tests run at `89bb4e94` on `AgentPlatformAudit`, all passing: `AgentPlatform.Audit.Tests` 76/76; `AgentPlatform.WebApiGateway.Tests` filtered to
`PlatformAudit*`, `RequestAuditPipelineTests`, `ArtifactRoutesHttpTests`, `AuditExportHttpTests`, `PlatformHostAuditTests` and `ConnectionWizardHttpTests`
87/87; `AssetSecretBindingAuditTests` 2/2 (no Broker needed); `SlaMonitorSweepAuditTests` 3/3. The full AgentRunner suite was not run (per the brief).
Regressions checked: no `src/CredentialBroker` or migration changes, so the Broker, append-only permissions and hash chain are unchanged; authentication
changes are doc comments only; 401/403/404 answers are unchanged (the dev routes still answer 404 when disabled).

**Status after revision cycle 2** (Backend Dev (audit), 2026-11-20; fixes and tests in `ee3d2b11`; the Security Engineer's text above is unchanged):

| # | Status | Fix | Test |
|---|---|---|---|
| PA-F13 | Fixed in `ee3d2b11` | `ProviderApiKey` rule added to `AuditSecretGuard.Patterns` (tightening only, same 250 ms timeout, a timeout still refuses): `sk-`, `AIza`, `gsk_`, `xai-`, `hf_` prefixes, not preceded by a letter or digit | `CatalogAndGuardTests.ProviderKeyPrefixes_MatchTheProviderApiKeyRule` (each prefix, the rule itself, not a long-run rule); `ProviderKeyPrefixes_InsideWordsOrShort_Pass` (`risk-...`, `task-...`, `desk-...`, `sk-short`, `hf_model`, `xai-grok`); `SecretShapedValues_AreRefused` (six new cases); `PlatformAuditHttpTests.NoSecretOrPersonalData_ReachesTheNewRows` (route key `sk-proj-` plus 24 characters recorded as `"routeKey":"invalid"`). Audit, CredentialBroker and the audit Gateway classes pass, so no real event type refuses a legitimate value |
| PA-F14 | Fixed in `ee3d2b11` | `///` restored on `RequestAuditMiddleware` and `RequestAuditExtensions`; no other `////` or `// <summary>` in the branch's changed files | n/a |
| PA-F15 | Fixed in `ee3d2b11` | `AddAgentRunnerInfrastructureCore` resolves `IAssetSecretBindingAudit` with `GetRequiredService`: a composition without `AddRunnerAuditing` cannot resolve `IAssetValueSource` or the DTF `TaskHubWorker`, so the Worker fails at start instead of handing out values unaudited. The Worker boot tests that enumerate hosted services now compose `AddPlatformAuditing` and `AddRunnerAuditing` as `Program.cs` does | `RunnerAssetAuditCompositionTests.WorkerComposition_AssetSource_AuditsTheSecretBinding` (Program.cs order; `ResolveForRunAsync` of a seeded secret asset writes exactly one `runner.asset.secret-bound` row, Service principal, asset id, never the value or the name); `CompositionWithoutTheAuditPort_FailsToResolve` (`IAssetValueSource` and `TaskHubWorker` throw, naming the port) |
| PA-F16 | Accepted, documented in `docs/audit.md` 6a ("Accepted limits of the authenticated lane") | n/a | n/a |

QA items in the same commit: QA-12 `FirstSeen_IsOncePerTokenId` closes every coalescing window before reading and asserts one first-seen row and no
summary row (it fails with `TryMarkFirst` disabled, checked locally and not committed); QA-14 `ResolveAssetsRunIdTests` (`<guid>`, `<guid>:w1`,
non-GUID, empty, null); QA-15 `EveryAuditedUserRoute_WritesItsDeclaredEvent_WhenReached` drains the deferred queue before looking for the fallback
row; the xUnit2031 warning in `PermissionMissing_403_IsAudited_WithThePermission` is gone.

## 9. Owner questions

- **Q1:** `CallerHostReported` for today's platform-run Runners names a platform host. The brief shows it to tenant Admins; ADR 0005 hides platform hosts. Built as the brief says; confirm or hide it until tenant machines exist.
- **Q2:** `TokenIssuer` and `TokenAudience` are kept in the tenant Admin view (they name the identity provider and the platform audience, not a machine). Confirm.
