# Threat note: logins by name (`build-browser-connection-wizard`, part A3 to A6)

> **Superseded in part (build-project-connections revision 3, not yet merged, owner 2026-11-26):** the platform no longer takes, stores or writes a login value; the write-only vault port, PUT replace and `CredentialLogins:Store` are retired, and the existence check runs through the Credential Broker. This note is kept as the record of the earlier write path (its abuse cases about the writer no longer apply); the current model and its residual risks are in `project-connections.md`, section 8.

<!-- File: credential-logins.md. Threat note for the backend of "logins by name" (brief .claude/skills/build-browser-connection-wizard/SKILL.md, part A3 to A6; owner, 2026-11-25):
     a Console-to-vault WRITE path for a username and password, a tenant scope registry, the derived scope and target type, a write-only vault port with a Development file store
     shared with the Credential Broker, and the audit of every add and replace. Written for the Security Engineer to review. Controls are numbered CL1..CL30; each names the test that
     proves it. Style follows connection-wizard.md and queue-consumer.md. Part A1 and A2 (the Browser type and its start-page probe) and part B (the Console) are not covered here. -->

- **Status:** written with the build, 2026-11-26. A change to a control after review goes back to the Security Engineer.
- **Inputs read:** the brief; `docs/secrets.md`; `docs/audit.md` (sections 6 and 6a); `docs/architecture/threat-models/connection-wizard.md` and `platform-audit.md`;
  `StoreBackedSecretBackend` (name rule, CC-F10); `DevelopmentSecretStore`; `EndpointAudit.cs` (what the audited pipeline harvests); `IAssetCreator` and `AssetWriterService`;
  `IProjectAccessPolicy`; `CredentialHostRules` (the binding rule, unchanged); migrations 0049, 0053 and 0065 (grant style).
- **Words:** MUST and MUST NOT are requirements. "Same 404" means the answer for a foreign or unreachable item is exactly the answer for a missing one. "The login" is the pair
  `{ username, password }`. "The vault" is the secret store the Credential Broker reads (a file in Development).

## 1. Scope

In scope: `POST` and `PUT /api/v1/credential-logins`, the two read routes, the tenant scope registry `security.TenantCredentialScopes`, the "scope allowed" decision (save,
approval, picker, promotion), the write-only port `ICredentialSecretWriter`, the Development file store and its shared use by the Broker, the derived scope and target type, the audit
events, the rate limit.

Out of scope: production vault writers (HashiCorp KV, Azure Key Vault, CyberArk Conjur: a named follow-up, section 8), the binding rule and the approval rule (unchanged), the Broker's
lease rules, per-project login scoping (deferred by the owner), the Console.

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| A1 | The login (username and password) | A real credential for the customer's system. It must reach the vault once and never again be readable by the Platform API or the Console. |
| A2 | The vault name `credentials/<tenant>/<target>/<scope>` | It decides which tenant's connection gets which credential; a collision hands one tenant's login to another. |
| A3 | The scope registry and the platform list | A scope a tenant can invent is a scope its workflows can promote and its connections can bind. |
| A4 | The Credential asset | It points runs at a scope; it holds no secret but it selects one. |
| A5 | The audit trail | Every add and replace must be provable, and must not become a second copy of the secret. |
| A6 | The existing login of a connection in use | Overwriting it breaks or redirects a running integration. |

## 3. Actors and trust boundaries

- **A user with `connectors.manage`** (tenant Admin and Project Owner today): trusted to add a login for their tenant; not trusted for ids, scope names, target types or tenants (all derived or
  taken from claims).
- **Any other user, a service principal, an anonymous caller:** refused (403 or 401). A service principal never reaches these user routes.
- **Another tenant's user:** must learn nothing: same 404, no shared scope, no shared name.
- **The Platform API process:** holds the write path but MUST NOT be able to read a login back (no read method; a production writer holds a write-only vault policy).
- **The Credential Broker:** the only reader of the vault; its lease rules and the binding rule decide who gets the login (unchanged).
- **The browser and the network between it and the Platform API:** carry the login once over TLS (the platform standard); the request is never cached (`Cache-Control: no-store`).

## 4. The write path

`Console -> POST /api/v1/credential-logins -> CredentialLoginService -> ICredentialLoginVault -> ICredentialSecretWriter -> vault`. The body is read by hand (8 KiB cap, one JSON object of
strings), validated, handed to the writer in one `LoginCredentials` object (prints `[redacted login]`) and dropped. The platform database receives only the scope row (names and ids) and a
Credential asset (target type and scope name). Order: validate, derive the scope, require a store, rate limit, asset name free, **required audit Granted first**, reserve the scope row,
write the secret, record `LoginWrittenAt`, create the asset. A replace is the same order for an existing asset.

## 5. Abuse cases and controls

| # | Abuse or failure | Control | Proof |
|---|---|---|---|
| CL1 | A caller without `connectors.manage` adds or replaces a login | Server-side `CatalogCallerGuard` (database personas) on every route, tenant and user from validated claims; a persona without the code is 403 and nothing is stored | `CredentialLoginsHttpTests.PersonaWithoutConnectorsManage_Is403` |
| CL2 | A service principal calls the user routes | `[AuthorizeCaller(PrincipalKind.User)]` on the controller | `ServicePrincipal_IsRefused` |
| CL3 | A caller without a token | 401 | `NoToken_Is401` |
| CL4 | A caller chooses the tenant, the scope or the target type (a body field) | None of these is read from the body: the tenant and user come from the principal, the target type from the connection type, the scope from the connection name; extra members are ignored | `Add_StoresTheLogin_DerivesTheScope_AndLeaksNothing` (sends `scopeName`, `targetType`, `tenantId`), `CredentialLoginRulesTests` |
| CL5 | A REST or unknown connection type is given a login | 400 `LOGIN_TYPE_NOT_SUPPORTED`, nothing stored | `Add_RestConnection_IsRefused`, `Add_DerivesTargetTypes_RefusesRest_AndSuffixesCollisions` |
| CL6 | **Overwrite of a login in use** by an add: a second add derives the same scope | An add never writes a scope whose login was written: the scope is `-2` to `-99`, then 409 `LOGIN_SCOPE_EXHAUSTED`. A scope row with no login written (an earlier failed attempt) is reused. Because `LoginWrittenAt` is set right after the vault write and before the asset is created, a failed asset creation cannot leave a live login on a scope the next add could take | `Add_CollisionsTakeASuffix_AndThePlatformListCannotBeSquatted`, `Add_ReusesAnUnwrittenReservation`, `Add_AssetFailure_WritesAnErrorRow_AfterMarkingTheScopeWritten`, `Scopes_State_Reserve_Mark` |
| CL7 | **Overwrite of another login by a replace** | A replace is by asset id and only for a pair THIS tenant registered; a platform-list scope, another tenant's asset, an unreachable project's asset and an unsupported type are the same 404 | `Replace_EveryMiss_IsTheSame404` (service and HTTP) |
| CL8 | **Scope squatting** (typing a name to take a platform scope, or another tenant's) | Platform-list names are treated as taken when deriving; tenant rows are keyed by tenant (a name in two tenants is two rows); a name a tenant registered is its own | `Add_NeverUsesAPlatformListScope`, `Scopes_State_Reserve_Mark`, `TenantScopeAllowedTests` |
| CL9 | A tenant's scope is used by another tenant (save, approval, picker, promotion) | "Scope allowed" is the platform list OR the CALLER'S tenant row, in `SqlConnectionStore.IsScopeAllowedAsync(tenantId, ...)`, `SqlCredentialScopeCatalog` and `PromotionReadiness`; another tenant's row never counts | `IsScopeAllowed_PlatformList_OwnRow_NeverAnotherTenantsRow`, `AnotherTenantsScope_IsRefusedAtSave`, `Catalog_ListsThePlatformListAndTheCallersOwnScopes_NeverAnotherTenants`, `TenantScopePromotionTests` |
| CL10 | The scope registry is edited or emptied through the application role | Migration 0065: `DENY DELETE`, `DENY UPDATE` on every column but `LoginWrittenBy` and `LoginWrittenAt`; the Runner and Broker role `DENY INSERT, UPDATE, DELETE`; CHECKs for the three target types and the Broker's scope rule | `Grants_AppRoleCanMarkButNeverDeleteOrRekey_RunnerCannotWrite`, `Table_RefusesWhatTheBrokerCouldNeverServe` |
| CL11 | **A secret in a response, a log line, an exception or a problem body** | No response type has a value member; `LoginCredentials` prints a fixed marker; messages are fixed text naming at most a field; the service logs only ids and the target type; vault, asset and audit failures are logged by exception type; a hostile vault exception message is never surfaced | `Add_StoresTheLogin_...AndLeaksNothing`, `Add_VaultFailure_WritesAnErrorRow_...`, `AssertNoSecretAnywhere` in the service and HTTP tests (including the captured host log) |
| CL12 | **A secret in request telemetry or model state** (a binder error quoting the body) | The write routes bind NO body parameter: the body is read by hand and any problem is a fixed 400, so a parser message that quotes a character of the text never exists | `Add_MalformedOrOversizeBody_IsAFixed400_ThatEchoesNothing` |
| CL13 | **A secret in the audit pipeline's argument harvest** | The routes have no body parameter, the event declares no username, password, connection name or login name attribute, and the pipeline never takes text from a body | `AuditPipeline_CannotHarvestTheBody`, `Add_StoresTheLogin_...` (every audit column checked) |
| CL14 | A secret in the platform database | Only the scope row and a Credential asset (target type and scope name) are stored; a test searches the asset text and JSON columns for the password | `Add_StoresTheLogin_...` |
| CL15 | The password is cached by a browser or proxy | `Cache-Control: no-store` and `Pragma: no-cache` on every route, success and error | `Capabilities_AreOpen_AndNoStore`, `Add_StoresTheLogin_...`, `Replace_RewritesTheStoredLogin` |
| CL16 | **Replay** of a captured POST | A replayed add finds its asset name taken (409) or derives the next scope; a replayed replace rewrites the same value and is audited again. Authentication is the platform's bearer token (short-lived); no new mechanism. A replay cannot read anything | `Add_NameTaken_Is409_AndStoresNothing` |
| CL17 | **Rate abuse** (guessing names, flooding the vault or the audit chain) | 10 per user per 10 minutes and 30 per tenant per hour, 429 `LOGIN_RATE_LIMITED`, refused attempts audited Denied. Limits are per process (residual risk R2) | `Add_IsRateLimited_Per_User`, `RateLimiter_PerUser_TenInTenMinutes`, `RateLimiter_PerTenant_ThirtyAnHour` |
| CL18 | An add that cannot be audited | The Granted row is REQUIRED and written first; when it cannot be written nothing is stored (503); a Denied or Error row is best effort and logged by exception type | `WhenTheRequiredAuditWriteFails_Is503_AndNothingIsStored`, `Add_WhenTheRequiredAuditFails_NothingIsStored` |
| CL19 | A failure after the Granted row leaves a half-state | Fixed Error codes (`SCOPE_CONFLICT`, `VAULT_WRITE_FAILED`, `SCOPE_MARK_FAILED`, `ASSET_CREATE_FAILED`); the scope row stays unwritten when the vault write failed (reusable), is marked written before the asset is created | `Add_VaultFailure_...`, `Add_AssetFailure_...`, `Add_LostScopeRace_...` |
| CL20 | Oversize or hostile input (huge password, NUL, non-string members, a non-object) | Username 1 to 256, password 1 to 1,024, no NUL, names at most 200 and no control characters; body at most 8 KiB (`[RequestSizeLimit]` plus a length check) | `CredentialLoginRulesTests`, `Add_InvalidField_Is400_NamingTheFieldOnly`, `Add_MalformedOrOversizeBody_...` |
| CL21 | A name that breaks the vault name rule reaches the vault | One pure function, `CredentialSecretNaming`, is used by the Broker and the writer: ASCII letters, digits and inner hyphens, 1 to 40, checked on the raw text before lower-casing (CC-F10); the derived scope also obeys the table's CHECK | `Segment_RefusesWhatBreaksTheRule_WithoutEchoing`, `BrokerStaticName_IsTheSharedFunctionsName` |
| CL22 | **The Development file store used outside Development** | Both file classes refuse to be constructed outside Development; the host stops on `CredentialLogins:Store=Development` outside Development, without a file, or with an unknown value | `Writer_RefusesOutsideDevelopmentAndWithoutAPath`, `HostComposition_SelectsTheStore_AndStopsOnAMisconfiguration` |
| CL23 | The Development file is corrupted or half-written, or a hand-made row is lost | Atomic write (temporary file swapped in), a cross-process lock file, a file that cannot be parsed is never overwritten, other rows are preserved | `Upsert_ReplacesOneRow_AndKeepsTheOthers`, `Upsert_NeverOverwritesAFileItCannotParse`, `ConcurrentWriters_LoseNoRow` |
| CL24 | The Broker serves a stale login after a replace | The Development store re-reads the file when its write time or length changes (and for two seconds after a change) | `Reader_SeesLaterWrites_WithoutRestart_EvenForSameSizeRewrites`, `Broker_IssuesALoginWrittenAfterItStarted_WithoutRestart` |
| CL25 | A login added from the Console is delivered to a host nobody approved | Unchanged: the binding rule (`CredentialHostRules.Decide`) delivers only to the destination of a connection revision a second person approved. Adding a login approves nothing | not changed here |
| CL26 | The Platform API reads a login back | No read method exists on `ICredentialSecretWriter` or `ICredentialLoginVault`; a production writer must hold a write-only policy (section 8) | design; `ICredentialSecretWriter` has one method |
| CL27 | A foreign or unreachable project asset is listed | The list shows tenant-wide assets plus project assets the caller reaches through `IProjectAccessPolicy`; reads are tenant filtered in SQL | `List_FiltersByProjectReach_AndNeverReturnsAValue`, `AssetReader_ListsFindsAndCounts_ForTheTenantOnly` |
| CL28 | An add creates an asset the caller may not create | `assets.manage` is required for an add and checked BEFORE a secret is stored | route enumeration note; `PersonaWithoutConnectorsManage_Is403` |
| CL29 | A failed audit write is mistaken for a success | The required write's failure propagates unchanged (nothing stored) and the pipeline answers 503 and queues its own Error row | `WhenTheRequiredAuditWriteFails_Is503_AndNothingIsStored` |
| CL31 | **Replace of a login an Active connection uses** (SE-L01): a `connectors.manage` holder swaps the login behind an approved connection, so an approved connection silently sends another account | A replace of a pair used by ANY Active revision of the tenant (archived connections count too) also needs `connectors.publish`, checked server-side (403 `PUBLISH_REQUIRED`, audited Denied); a pair used by Drafts only keeps `connectors.manage`. The replaced audit rows carry `activeConnectionCount` (a count only). The replace is stamped (`LoginReplacedAt`, `LoginReplacedBy`, migration 0067) and the connection detail and the approval credential line show "login replaced when, by whom" (display name, never an e-mail); the list shows `activeConnectionCount` so the Console warns before asking | `Replace_OfAPairUsedByAnActiveConnection_NeedsPublish_AndAuditsTheCount` (service and HTTP), `Replace_CountsArchivedActiveConnections_ForThePublishRule`, `AssetReader_CountsActiveConnections_IncludingArchivedOnes`, `Scopes_MarkLoginReplaced_ShowsWhenAndByWhom`, `ConnectionLoginMarkerTests` |
| CL32 | A pair on the platform list AND the tenant list is replaced as if it were the tenant's (SE-L02) | `IsTenantRegisteredAsync` is false when the pair is also on `registry.AllowedCredentialScopes`: operator curated wins, the replace is the same 404 and the vault is untouched | `Scopes_IsTenantRegistered_IsFalseWhenThePairIsAlsoOnThePlatformList`, `Replace_OfAPairOnBothLists_Is404_AndTheVaultIsUntouched` |
| CL33 | Two simultaneous adds share a reservation and the second overwrites the first's login (SE-L03) | The add holds an exclusive `sp_getapplock` (session owner, zero timeout) per (tenant, target type, scope) from re-reading the scope state through marking the login written, released on every path (dispose, then the connection closes); a second add that cannot take it is 409 `LOGIN_SCOPE_CONFLICT` (nothing waits); a reservation is reused only under the lock | `Add_TwoConcurrentAddsOfTheSameName_OnlyOneWrites`, `Add_WhenTheScopeLockIsHeld_IsAConflict_AndTheLockIsReleasedOnEveryPath`, `Scopes_TryLock_IsExclusivePerScope_AndReleasedOnDispose` |
| CL34 | The Development Platform API can read the logins it wrote (SE-L04) | The writer has its own key (`CredentialLogins:Development:File`), used only by the writer composition; the scripts give `Secrets__Development__CredentialsFile` to the Broker only; and the platform secret provider refuses every `credentials/...` name ("not found", the store is not asked) in every host | `AfterAWrite_ThePlatformApiHostCannotReadTheLoginBack`, `Get_RefusesCustomerCredentialNames_WithoutAskingTheStore`, `HostComposition_SelectsTheStore_AndStopsOnAMisconfiguration` |
| CL35 | **Unlimited refused attempts** (validation failures and 404s came before the rate limit and each wrote an audit row) (SE-L05) | A separate, larger per-user budget of refused attempts (30 per user per 10 minutes) is checked FIRST: over it the answer is 429 `LOGIN_RATE_LIMITED`. **Beyond the budget no audit row is written** (not coalesced): the 30 Denied rows inside the budget are the trail, the pipeline's own record is suppressed, and an operational log line (ids only) records each refusal | `Refusals_BeyondTheBudget_Are429_WithoutAuditRows`, `RefusedAttempts_BeyondTheBudget_Are429_WithAtMostTheBudgetsDeniedRows` |
| CL36 | Concurrent Development writers lose a row because the lock file answers "access denied" on Windows (SE-L06) | `TakeLock` retries on `UnauthorizedAccessException` as on `IOException` | `ConcurrentWriters_LoseNoRow` (16 writers, 96 writes) |
| CL30 | A login is added for a platform with no store | `canAdd: false` with `LOGIN_STORE_NOT_CONFIGURED`; POST and PUT answer 501 with the plain message; nothing is written | `WithNoLoginStore_Is501_AndWritesNothing`, `Add_WithNoStore_Is501_WithThePlainMessage` |

## 6. OWASP check (this part)

A01 checked (CL1 to CL4, CL7, CL9, CL27); A02 checked (CL11 to CL15, CL26, no secret in the database or in a log); A03 checked (parameterised SQL only, the name rule, the body read by hand);
A04 checked (the write path does not bypass the Broker's isolation or the binding rule; production writers are deferred rather than shortcut); A05 checked (the Development store is refused
outside Development, deny by default, no debug endpoint); A06 not applicable (no package added); A07 checked (the platform's bearer authentication, no second mechanism); A08 checked (the body is
parsed strictly and every field validated before use); A09 checked (CL18, CL19: every grant and refusal is audited through `IAuditWriter` with the platform's conventions); A10 not applicable (no
outbound call is made by these routes; the vault writer in Development is a local file).

## 7. Decisions

1. **Deviation from the brief's order: `LoginWrittenAt` is set before the asset is created** (the brief says after). A scope whose login was written but whose mark failed would be reusable by the
   next add, overwriting a login that may already be in use; marking first makes an orphaned scope (no asset) harmless instead. Cost: a scope row that is "taken" with no asset (a failed
   asset creation), visible only in the registry.
2. **An add also needs `assets.manage`** (the Credential asset is created through the Assets service's own port, which checks it). Admin and Project Owner hold both today.
3. **The audit Granted row of an add has no asset id** (the asset does not exist yet); the target type and the derived scope identify it. A replace carries the asset id.
4. **Refused-before-store requests are audited Denied; a refused add never reserves a scope or spends a vault write.** The rate-limit slot is taken after the store check, so a platform with no store
   spends none.
5. **A scope on the platform list is "taken"** for derivation (CL8), so a login can never silently reuse an operator-curated scope's name.
6. **With zero dev logins the Broker no longer falls back to synthetic in-memory values** (the dev scripts now always run it on the Development store so a Console login needs no restart); a credential
   request fails closed until a login exists.

## 8. Residual risks and follow-ups

- **R1: production vault writers are not built.** Until they are, `CredentialLogins:Store=None` and the Console says "Ask your platform team to store the login for `<scope>`". The writers (HashiCorp KV,
  Azure Key Vault, Conjur) go in `src/Secrets/*Adapters*` and need the **write-only policy** in `docs/secrets.md` ("Logins by name"): create and update on `credentials/*` of the Broker's prefix; no read,
  list or delete. A review of each writer's policy is a condition of building it. **SE-L07:** a write-only `credentials/*` policy still lets a compromised Platform API overwrite ANY tenant's login (the
  policy cannot tell tenants apart), so a production writer must also assert that the tenant segment of the name equals the caller's validated tenant before it writes, and cross-tenant write
  monitoring (an alert on a write whose tenant differs from the request's, from the audit rows) is a condition of building each writer, reviewed with its policy.
- **R2: the rate limiter is per process.** With several Platform API instances the effective limit is the sum. The required audit row and the 10-per-10-minutes per-instance limit remain; a shared limiter
  is a follow-up.
- **R3: the Development file is plain text** in a git-ignored folder on a developer machine. It exists only in Development and holds the same demo logins the file always held.
- **R4: a static vault keeps the old value valid** after a replace until the vault itself rotates it (existing limit, `docs/secrets.md`, "Static vaults are standing secrets").
- **R5: tenant-wide only.** Any `connectors.manage` holder can replace a tenant-registered login that no Active connection uses; the project-admin refinement is deferred by the owner. **Revision cycle 1 (SE-L01):**
  replacing a login that an Active connection uses (archived ones count) needs `connectors.publish` as well, and the replace leaves a visible marker (who and when, on the connection and on the approval view). A
  **pending second-person replace** (the new login takes effect only after another person approves it) is a follow-up for the owner; until then the marker and the audit row are the control.
- **R6: a replace with the same value is indistinguishable** from a change in the audit trail (the value is never recorded). Accepted.
- **R7: two separate copies of the segment rule remain** (`CredentialSecretNaming` in `Secrets.Domain` and `CredentialScopeNameRule` in `AgentCatalog.Domain`, which cannot reference the Secrets component). They are covered by one test set each; unifying them needs a shared leaf project.

## 9. The start-page probe (build-browser-connection-wizard A2)

**What it is.** The Browser wizard's Test step makes the Runner open the connection's start URL once in a fresh browser (`IBrowserStartPageProbe`, kind `BrowserOpen`). It is the only new outbound action of this chunk.

**Controls.**
- **BP1 No credential, ever.** The probe has no lease, no Broker call and no secure-text path; the row's credential mode is `NotNeeded`. A login is therefore never typed or delivered by a Test; it still goes only to the destination of an approved connection (unchanged).
- **BP2 Same launch path as tool sessions.** `BrowserSessionService.OpenAsync`: memory floor, capacity limiter (per Runner, tenant and run; the test id is the run id), fresh random profile folder, own egress proxy and credential, the fixed protections for every request and redirect hop (metadata and link-local addresses, platform endpoints, loopback outside Development). The start URL is checked against the same policy before any browser starts (`BROWSER_BLOCKED`).
- **BP3 Nothing stored from the page.** No evidence (screenshot, trace and the artifact store are off), no downloads, no page text or title. The final URL is reduced to one boolean (`sameOrigin`, compared with the start origin) and dropped; the row holds only the fixed code, the main document's HTTP status, the elapsed time, `NotNeeded` and `{"sameOrigin":true|false}` in `PreviewJson`. The audit record (`runner.connector.fetch-completed`, kind `BrowserOpen`) carries the host only.
- **BP4 Bounded and closed.** One navigation, 20 seconds; the session, its proxy and its profile folder are closed in a `finally` (success, failure, cancellation, exception). Driver exceptions never reach the row, a log line or an audit attribute (type only).
- **BP5 Ids only from the API.** The row holds ids and the kind; the Runner reloads the connection and revision by id and the claimed tenant and takes the start URL from the revision, never from the row. A definition that is not a Browser one completes `BROWSER_UNAVAILABLE` without opening anything; the API refuses `browserOpen` for other engines (400 `TEST_KIND_INVALID`).
- **BP6 Same limits and audit as other tests.** One open test per connection, 10 per tenant per minute, 10 per user per 10 minutes, 20 per connection per hour, `connectors.test.requested` written before the row.

**Residual risks.** (a) SSRF-by-design is bounded by the fixed protections only (no host list, owner decision 2026-11-20): a user with `connectors.manage` can make the Runner open any address the protections allow, including private intranet addresses; the result reveals only a code, a status, the elapsed time and whether the origin changed (timing and status are a weak reachability oracle, the same as the HTTP reachability test). (b) The probe runs a real browser, so a hostile page runs script in the sandboxed, resource-capped Chromium; it can reach only what the proxy allows. (c) `sameOrigin` false is advice for the Console, not a block: the secure-text origin rule (a secret is typed only on the connection's start origin) is what enforces it at run time.
