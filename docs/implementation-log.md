# Implementation log

A running record of what landed on `master`, newest first. It covers what was achieved, not how it was reviewed.
- Add an entry whenever a chunk or a notable change lands.
- Review detail lives in `.claude/build-status.md`.
- The current state lives in `docs/platform-status.md`.

**Entry format:** date, commit, chunk or source, then what changed for users or developers, and any follow-ups.

---

## 2026-11-27: Tabular file reading, T1 to T3 (branch `feat/tabular-file-reading`, chunk `build-tabular-file-reading`, not yet merged; no migration)
- **T1 (453a92e7).** `src/TabularFiles`: a pure BCL CSV and `.xlsx` reader (`ITabularFileReader`) with hand-written zip central-directory pre-scan, real-byte decompression caps, hardened XML settings, field-name rules and typed cells.
- **T2 (aef3ba07).** The Runner node type `file.read_table` ("Read table"): executor, one shared artifact scoping rule (`RunArtifactScope`, now also used by `read_document`), concurrency gate, options, descriptor, promotion rule and the required audit event `runner.file.table-read`.
- **T3.** The Development-only `--dev-read-table=<file> --run=<runId>` command on the Runner host (stores the file as an encrypted artifact of the run and reads it through the same executor; counts and codes only in the logs), with tests; status docs.
- **T3b.** `POST /api/v1/projects/{projectId}/table-preview` (owner approved the preview, 2026-11-27): the Studio sample-file preview in the Platform API with every SE-T20 condition (user principals, `workflows.author`, project 404, 17 MiB limit before reading, `MultipartReader` into bounded memory with no `IFormFile` or temp file, gate of 1 with 429 `PREVIEW_BUSY`, 15 s deadline, 20 per user and 60 per tenant per minute, 20 rows and 1,000-character values, nosniff) and the audit event `table.preview.read` (Granted required before the rows; fail closed with 503). Reads with the same `ITabularFileReader`, stores nothing. The owner's answers (upload route later, preview yes, caps 500 rows and 256 KB) are recorded in the chunk brief.
- **Follow-ups.** No user upload route (a separate later chunk, owner); Studio editor and help page wait for the owner's mockup (T4); no real-Excel-saved fixture; no agent-facing `read_table` tool; `RunStepsAnalysis` classifies the node as Other; `XlsxInspector` pre-scan (TF-R10, SE-T25).

## 2026-11-27: Link login checks hardening (branch `feat/project-connections-b`, not merged): the link approval takes the connection lock first (R2), the Runner writes no evidence hash unless the delivered lease names the same link revision and scope (R3), residuals R1 and R4 to R7 recorded in the threat notes; the link tests share the schema-mutating test collection.

## 2026-11-27: Project connections part B merged (9d01ddec; migrations 0072-0074)
- Merged with owner approval after the full suites on AgentPlatformOwnerTest: AgentRunner 1039/1040 (RelationalWizardEndToEndTests passed alone), AgentCatalog 1084, AgentHarness 87, AssetsService 104, BrowserEngine 317, CredentialBroker 348, CredentialHosts 289, EmailIntake 164, QueueConsumer 63, RelationalEngine 787 (Live classes excluded: they create scratch databases), Secrets 297, PlatformApi 89/90, WebApiGateway 1447/1451; Console build clean, vitest 2560/2560.
- Remaining failures are SQL timeouts and slow lease cycles on the oversized test database (about 266,000 users and 75,000 tenants of leftover test data), not part B code: ProjectMembershipScaleHttpTests (2) and BackgroundServiceLeaseHostTests (also failing before part B code). The owner approved the merge and a cleanup of the test database.
- Owner decisions: the recommended defaults for all ten, except decision 8 (owner): read-only only, no DML or DDL; approval of queries and of project links that can run queries is refused while the login can write or is unchecked. Open follow-up R1 (deferred by the owner until after testing): links left unjudged by a later connection approval keep running.

## 2026-11-27: Project connections part B, owner-requested revision: project link logins meet the read-only rule (merged 2026-11-27, 9d01ddec, branch `feat/project-connections-b`; migration `0074`)
- **Owner request.** A project link's login must be read-only, like the connection's own login (this answers the owner question left open in revision cycle 2).
- **Slice L1 (migration 0074).** Job kind `LinkLoginCheck` on the relational job table with a tenant-matched `LinkRevisionId`, insert guards (link of the same connection, a revision with a pair), one open job per connection, evidence index.
- **Slice L2.** Broker purpose `LinkLoginCheck` (explicit authorization of the Active revision, the link, the link revision and the pair), a Runner job that reads write rights only and audits `relational.link-login.checked`, and a run-time gate in the Runner (`WRITABLE_LOGIN_NOT_ALLOWED` for can-write evidence; no evidence still runs).
- **Slice L3 (this entry).** `POST/GET /api/v1/connection-links/revisions/{revisionId}/login-checks` (connectors.publish), audit `connectors.link-login.check-requested` (REQUIRED before the job), limits (per minute; 20 per user and 100 per tenant per hour), the revision view gains `loginCheck` and `approvalBlocked*`, and approving a link revision of a Relational connection whose scope can use queries is refused 409 `WRITABLE_LOGIN_NOT_ALLOWED` unless the evidence bound to (link pair + Active destination) is read-only. The same pure rule (`LinkLoginRule`, `LoginWriteRights.Judge`) serves the view, the early check and the approval transaction. Existing tests that approve links on SQL Server connections now record read-only evidence first.
- **Follow-ups.** Console slice (Check button, verdict, blocked banner); help page; the Runner's real-engine live check of a link login was proven in slice L2.

## 2026-11-27: Project connections part B, revision cycle 2 (merged 2026-11-27, 9d01ddec, branch `feat/project-connections-b`; no migration)
- **Blocking finding fixed (A-B-A).** A wizard save that changes the credential pair of an existing relational Draft while a relational job is open is refused 409 `JOB_OPEN` under the connection lock (`SqlConnectionWizardStore`); an unchanged pair still saves. The Console already words `JOB_OPEN` on a wizard save.
- **Case consistency.** The write-rights evidence compares the credential pair ordinally, like the target hash.
- **Residuals recorded** (both threat notes): the Broker lease does not return the issued scope; database names are lower-cased in the target hash; a link login is not checked for write rights at run time (owner question).

## 2026-11-27: Project connections part B, revision cycle 1 after the Security Engineer's acceptance review (merged 2026-11-27, 9d01ddec, branch `feat/project-connections-b`; migration `0073`)
- **Blocking finding fixed.** A Connection Test is write-rights evidence only for the credential pair and destination it tested: migration `0073` adds `TestedTargetSha256` to the job table (NULL to value once, Test jobs only); the Runner stores `WriteRightsTarget.Hash` of what it read twice and connected to; the approval compares it with the revision's current pair and destination under the approval lock (NULL is not evidence). The login-swap rule refuses a swap to an unchecked or writable login even with unchanged queries.
- **Also.** The wizard job read ignores QueryTest jobs (same 404); a statement reading more than 100 distinct names is refused `QUERY_NOT_READ_ONLY`; the query test limits are checked (advisory) before the Granted audit row; `GET query-tests/{jobId}` writes `connectors.query.test-read`; Discover items carry `objectKind`; doc comments added to the new test files and fakes.
- **Residuals recorded** (both threat notes): evidence is point-in-time with no age limit; an operator can re-point a vault entry to a writable login without a platform event; the per-tenant hourly limit may exceed 100 by a few under parallel requests on different connections (the Broker cap is the backstop); sensitive column names are matched case-sensitively (maker masking is not a control; the readTable drift check is ordinal too).

## 2026-11-27: Project connections part B, backend and Runner (merged 2026-11-27, 9d01ddec, branch `feat/project-connections-b`; migration `0072`)
- **What landed (slices B1 to B3b; the Console is slice B4).** Migration `0072` (QueryTest job kind, query test payloads with the retained text hash and declarations, grants by DENY). Relational engine: object kinds on introspection and proposals, validator `ReadsFrom` and `@name` finder, exact text-to-type binding, `OperationFingerprint` and `OperationVersionRules`, the QueryTest Broker purpose with its own cap and Active-only rule, `TestQueryAsync`, the Runner's query test job. Platform API: the Data routes and query test routes, the key rule on every Draft-save and publish path, link choices with `kindLabel` and `waitingOperations`.
- **Slice B3b (this entry's last step, the approval side).** (1) Approval re-checks the Draft against every ever-published version under the definition row lock (400 `OPERATION_KEY_REUSED`, audited Denied). (2) Owner change 2026-11-27: approving a submission that adds or changes a query is refused 409 `WRITABLE_LOGIN_NOT_ALLOWED` unless the newest write-rights result for the revision being activated is a checked read-only login; the submission view shows `writeRights` and `queryApprovalBlocked`. (3) The approved audit record carries `queriesAdded`, `queriesRemoved`, `itemsAdded` and the query keys. (4) The approver's diff lists Relational operations in full (SQL and reads-from only for `connectors.manage` and `connectors.publish`), decides "changed" by fingerprint and column set, shows `testedAt`, the columns a table gains with the number of links that picked it, and the tools pinned to a removed key. (5) The link approval view shows each Selected key's description and reads-from. (6) The Runner's Connection Test marks an unanswered write-rights probe `LOGIN_RIGHTS_UNKNOWN` so a failed probe never counts as read-only.
- **Tests.** AgentCatalog 1,019 passed (new: `ConnectionApprovalQueryTests`, `ApprovalEvidenceTests`, the link approval view test), WebApiGateway approval, data, link and audit classes passed (new: `QueryApproval_NeedsAReadOnlyCheck_OverHttp`), RelationalEngine application tests passed. Existing approval tests that approve a query now record a clean Connection Test first (`DataSupport.RecordTestAsync`).
- **Follow-ups.** Console slice B4 (Data tab, query editor, the blocked-approval message, link step, Studio) and help pages (B5 UI). The Console must word `LOGIN_RIGHTS_UNKNOWN`. The raw `definition.manifestJson` and the definition and export routes still show SQL to `agents.view` holders (owner decision 9(a)). R-P1 stays open for HTTP definitions.


## 2026-11-27: Project connections part A merged (f2cbe111; migrations 0069, 0070, 0071)
- Owner approved the merge after testing revision 3. Projects link to tenant connections with their own Credential asset, approved by a second person; logins come only from the vault (the Console never takes a value; the Broker checks presence); the connection page has one row of tabs.
- Merge run on AgentPlatformOwnerTest: AgentRunner 1023/1026 then the two failed classes passed after test fixes (600f65b8: the other-tenant lab test now expects LOGIN_NOT_IN_VAULT, the retired replace route test expects two Denied audit rows); AgentCatalog 947, AgentHarness 87, AssetsService 104, BrowserEngine 317 (79 skipped), CredentialBroker 306, CredentialHosts 287, EmailIntake 164, QueueConsumer 63, RelationalEngine 716, Secrets 297, PlatformApi 90, WebApiGateway 1414/1415 then the failed class passed (20/20); Console build passed, vitest 2502/2503 with the AgentHubPage timing flake, which passes alone. Databases unchanged.
- On AgentPlatformDev, 0070 creates carried-over links and login assets from current usage when the owner's services next apply migrations.

## 2026-11-27: Project connections, revision 3, backend (merged 2026-11-27, f2cbe111; migration 0071)
Owner request 2026-11-26 ("logins only from the vault"), with the Security Engineer's amendments SE-R01 to SE-R08. **Backend, Runner, Broker and dev script only; the Console half (no password field anywhere, the entry name with Copy, vault status, the flat tabs) is the UI Dev's next chunk.**
- **No values.** `POST /api/v1/credential-logins` creates a pointer (scope row marked created, Credential asset with a kind) and writes nothing to a vault; it answers the logical vault entry name and the secret field names. Any value member is 400 `LOGIN_VALUES_NOT_ACCEPTED`. `PUT` (replace) is 410 `LOGIN_REPLACE_RETIRED`. `ICredentialSecretWriter`, the Platform API's Development writer and `CredentialLogins:Store` are removed. Audit `credentials.login.created` replaces `credentials.login.stored` (still registered so old rows read).
- **Vault check through the Broker.** Migration `0071` (`security.CredentialPresenceChecks`, grants by DENY only; `TenantCredentialScopes.CreatedAsLoginAt`). `POST` and `GET /api/v1/credential-logins/{assetId}/vault-check`; a Broker hosted service claims, re-validates, checks existence only (HashiCorp role or KV metadata, Azure versions listing, Conjur resource, the Development file), answers Present, Absent or Unknown (an error is never Absent), and closes stale rows after 5 minutes. Creating a login queues a check.
- **Run time.** The Broker denies `LoginNotInVault` (403 `LOGIN_NOT_IN_VAULT`) after every policy check from the backend's own not-found; the Runner shows "The login <name> is not in the vault yet. Ask your vault team to store it at <entry name>." and does not retry; an email intake pauses `LOGIN_NOT_IN_VAULT`. A browser secure-text lease denied this way is mapped too (it used to be CREDENTIAL_UNAVAILABLE).
- **`CredentialLogins:VaultEntryForm`** (Static or DynamicRole) chooses the name shown; it must match the Broker's backend.
- **Dev:** `scripts/dev-add-vault-login.ps1` and `.sh`.
- **Behaviour changes to note:** a missing vault entry for ANY run lease is now a 403 `LOGIN_NOT_IN_VAULT` (it was a generic 503); the existing Broker tests that expected the 503 now expect the 403. Migration `0071` was applied to AgentPlatformOwnerTest only.
- **Docs:** `docs/secrets.md` (rewritten "Logins by name: vault only"), `docs/audit.md`, `docs/platform-status.md`, `docs/local-development.md`, the threat note (section 8).
- **Revision 3 security fixes (SE-R3-01 to SE-R3-08):** the retired replace route audits its refusal (Denied, `LOGIN_REPLACE_RETIRED`); vault-check routes and the saved-logins list require the pair's registered project to be null or the asset's; a reused reservation is marked created; the Broker's `LoginNotInVault` audit row fails closed; HashiCorp metadata path built once; Azure `nextLink` same-origin only; the bash dev script always removes its lock; the platform provider's warm-up and refresh refuse `credentials/*`. Residual SE-R3-09 is in the threat note.

## 2026-11-27: Project connections, revision cycle 1 and 2 (merged 2026-11-27, f2cbe111; no migration)
**Revision cycle 2 (SE-A07, SE-A08):** `GET /api/v1/credential-logins/{assetId}/usage` resolves the asset first (missing, another tenant's, unreachable project, non-login target type: the same 404), then requires `agents.view` (403) and, for a shared asset, `assets.manage`, `connectors.manage`, `connectors.publish` or tenant Admin (403); the Console shows only "You do not have access to where this login is used." on a 403 and hides Replace password; help pages updated. The paragraph below describes cycle 1 and its open usage route is superseded.
Security Engineer and QA findings on `build-project-connections` part A. **SE-A02:** the binding reader counts Approved and Superseded revisions of removed links as "ever approved" and every Pending, Approved or Superseded link revision as referenced, so a removed link's pair stays bound to its host. **SE-A01:** one `LinkPairProvenanceRule` (CredentialHosts.Domain) for the link service and the Broker. **SE-A03:** a login the connection replaced is refused (400 `LOGIN_REPLACED_ON_CONNECTION`) and not offered. **SE-A04:** a hidden row carries no pending revision id. **SE-A05:** a project login is added by `connectionId` (name and type read server-side). Contract: link rows carry `operations` and `approvedRevisionId`; asset list items carry `assetId`; the usage route is open to whoever can see the asset and masks unreachable projects as "Another project". QA: barrier races (request and approve against an asset pair change, approve against change, repeated), carry-over then real Broker lease, two linked projects through the real Broker, the relational lab test seeds its links; the replay and crash-recovery hosts compose the real gate and pass. Residual: SE-A06 (pending operation rows are not frozen by a hash; needs an application-role grant split). Tests: CredentialHosts 273, AgentCatalog link classes 64, AssetsService 104, WebApiGateway link, login and asset classes 98, CredentialBroker link classes 59, AgentRunner classes touched 102 (one lab skip).

## 2026-11-26: Project connections, Broker and Runner (merged 2026-11-27, f2cbe111; migrations 0069 and 0070)
Queue step 11 part A, run-time half. The Credential Broker now issues the login of the run's project link (`ProjectLinkPolicy`; `RunSnapshot.ProjectId`; fresh `IProjectConnectionLinkReader`; `OperationKey` on the run lease; deny reasons `ProjectNotLinked`, `OperationNotAllowed`, `LinkLoginInvalid`; the 403 answers a fixed text and a `code`), also for email intake cycles; the Runner checks the link first in `DefinitionToolRuntime.RunAsync` (`IProjectConnectionLinkGate`, plain messages) and a refusal fails the step as Validation, not retried and not shown to the model (`ToolInvocationErrorKind.LinkRefused`); an intake with no link pauses `PROJECT_NOT_LINKED`. The audit holds the ISSUED pair, `linkId` and `linkRevisionId` (Broker trail, legacy issuance row, Runner delivery audits for HTTP, relational, mailbox and browser secure text) and a new best-effort `runner.connection.link-refused`. The binding reader counts link revisions (SE-P02, SE-P05). **The carry-over migration `0070` writes no audit rows** (the `Origin = CarriedOver` column is the record); on OwnerTest it created **178 links and 153 login assets**. No orchestration step changed. Tests: CredentialBroker 293, CredentialHosts 270, AgentRunner classes touched 279 (one pre-existing skip), AgentHarness 87, EmailIntake 163. SE-P15: the legacy Assets-service lease path is composed only with `credentialBrokerReachable: false` (never reaches the Broker) and `TcpLoopbackSessionProvider` is composed by no production host. The Console part and the help pages follow.

## 2026-11-26: Connections without plumbing merged (79c5314e, build-browser-connection-wizard, migrations 0065–0068)

- Browser (website) is a type in the Add connection wizard: start URL, browser per run or per step, evidence and downloads; Test opens the start page once; one approval by a second person.
- Logins by name: the Sign-in step for Browser, SQL Server and Mailbox offers a saved login or Add a login (sent once to the vault, never shown again); the scope comes from the connection name; adding a login creates a Credential asset; replacing a login used by an Active connection needs publish rights.
- The Credential asset form asks only for a name and a connection.
- A platform failure to get or keep a browser (low memory, launch failure, no engine, crash under a live session) fails the step instead of going back to the model; low memory has its own code, BROWSER_LOW_MEMORY. needs_review stays a successful step.
- Follow-ups: second-person approval of a login replace; production vault writers; project connections and shared logins (queue step 11); a failed step stops the run (step 12).

## 2026-11-26: Browser platform faults fail the step, revision cycle 2 (migration 0068)
Owner run b44ffd9a: the memory floor refused `open_browser` twice, the model got BROWSER_BUSY and submitted needs_review, and the run ended Completed. Now the floor is `BROWSER_LOW_MEMORY` (plain text, Infrastructure fault) and `BROWSER_BUSY` is only a real capacity limit. A platform fault (low memory, launch failure, engine not available, a browser that crashes under a live session, audit failure; a call for a session that does not exist, `BROWSER_SESSION_LOST` as a refusal, still goes to the model, which can open a new one; decided on the outcome by the runtime, not by code alone) is not handed to the model: the Harness stops with `ToolPlatformFault`, the agent.invoke node fails as `Transient` (retryable by the node's own retry policy, each retry a fresh browser) with a plain message, and the call stays in the step's tool calls. Page-level errors and capacity still reach the model; `needs_review` stays a successful step. The probe reports `BROWSER_LOW_MEMORY` (migration `0068`, applied to OwnerTest only). The failed-versus-needs_review rule is in the platform layer, not the templates (owner amendment 2026-11-26): the `submit_result` tool description says `failed` when the task could not be done at all and `needs_review` only when the work was done but a person should check it; the Harness has no fixed preamble, and the six templates carry no copy. Tests: BrowserEngine unit and runtime (busy versus launch failure), AgentHarness `ToolPlatformFaultTests` (mid-response fault, non-agent mode), AgentRunner `ToolPlatformFaultEndToEndTests` (real harness, executor and pinned browser binding), `ToolPlatformFaultNodeTests` (including the DTF retry policy and the default-attempts case), `BrowserOpenRunnerTests` (BROWSER_LOW_MEMORY row and constraint) and `BrowserDispatchTests`, template tests, Console wizard test. Help page `browser-automation.md` has an "If the browser cannot start" note.

## 2026-11-26: Logins by name, revision cycle 1 backend (migration 0067)
Security Engineer findings SE-L01 to SE-L07 on `build-browser-connection-wizard`. Replacing a login an Active connection uses now needs `connectors.publish` (403 `PUBLISH_REQUIRED`, audited Denied; replaced rows carry `activeConnectionCount`); the replace is stamped (migration 0067: `LoginReplacedBy/At`) and shown as `loginReplacedAt` and `loginReplacedByName` on the connection detail revisions and the approval credential line, and `activeConnectionCount` is on the login list. A pair on both the platform and tenant lists is the same 404 on replace. An add is serialised per (tenant, target, scope) with an applock. The Platform API writer has its own file key and the platform secret provider refuses `credentials/...`; the dev scripts give the Broker's key to the Broker only. A refused-attempt budget (30 per user per 10 minutes) answers 429 with no audit row beyond it. The Development file lock retries on access denied. Docs: threat note CL31 to CL36 with R1 and R5, `docs/secrets.md`, `docs/local-development.md`, `docs/audit.md`. Follow-up for the owner: a pending second-person replace.
Console part of revision cycle 1: a Browser connection's Test tab runs Open start page (browserOpen, same plain results and other-site warning as the wizard); Replace login warns with the approved-connection count and words 403 PUBLISH_REQUIRED; "Login replaced [time] by [name]" shows on the connection and, as a warning line, in the approval panel; help pages updated.

## 2026-11-26: Browser connections and logins by name, Console (no migration)
Chunk `build-browser-connection-wizard`, part B. The Add connection wizard gains the Browser (website) card and a Sign-in step for Browser, SQL Server and Mailbox: pick a saved login by name ("used by N connections"), add a login (user name and password go to the vault once, the page clears them at once, never shown again; greyed out with the platform's plain message when the vault takes no logins from the Console), or, for Browser, no sign-in. The user never types a scope or target type; Advanced shows what the platform derived. Browser Details use plain labels, Test opens the start page once with no login ("Open start page", a plain result per code, an other-site warning), Discover is skipped, Review has no tools and says agents use it through the Web Navigator template. The Credential asset form asks a Name and the Connection it is for, with target type and scope under Advanced. The approver reads the browser rows in plain words. Help pages updated (add-a-connection, connections, assets, browser-automation). The SQL Server and Mailbox wizard tests now go through Sign-in. Follow-ups: the connection's own Test tab for Browser, the production vault writers (backend follow-up).

## 2026-11-26: Browser connection type and start-page test, backend (migration 0066)
Chunk `build-browser-connection-wizard`, part A1 and A2. Browser is a connection type in the Add connection wizard (`browser`, "Browser (website)", Services; coming soon until a Runner registers Browser/playwright): a typed `browser` save object (start URL, session mode, evidence flags, downloads) becomes the revision's base URL and exactly five parameters; the definition is generated (auth none, no operations), there is no Discover step and no per-portal tool, and one approval by a second person activates it, with a plain-word diff for the approver. The Test step is the new `browserOpen` kind: the Runner opens the start page once in a fresh browser (same launch path as tool sessions, no credential, no evidence, no downloads, 20 s, closed on every path) and reports a fixed code, the HTTP status, the elapsed time and `sameOrigin`. Migration 0066 extends the ConnectionTests kind and result-code checks; `sameOrigin` rides in `PreviewJson`. A Web Navigator Use over a wizard-made connection is proved against the real secure-text asset check. Follow-ups: the Console (part B), a live Chromium run of the probe test on a machine where the engine launches.

## 2026-11-26: Logins by name, backend (migration 0065)
Chunk `build-browser-connection-wizard`, part A3 to A6 (the Browser type and probe, A1 and A2, and the Console, part B, follow). A user with `connectors.manage` can add or replace a login for a Browser, SQL Server or Mailbox connection: `POST /api/v1/credential-logins` (username and password sent once, the platform derives the scope from the connection name and the target type from the connection type), `PUT /api/v1/credential-logins/{assetId}`, `GET .../capabilities` and `GET ...?connectionType=`. The secret goes to a write-only vault port (`ICredentialSecretWriter`; no read method) under the one shared name rule `credentials/<tenant>/<target>/<scope>`; only the Development file store exists (shared with the Credential Broker, which re-reads it, so no restart), production vault writers are a follow-up and `CredentialLogins:Store=None` answers 501 with a plain message. New table `security.TenantCredentialScopes` (migration 0065): "scope allowed" is now the platform list OR the tenant's own row for save, approval, picker and promotion (supersedes C23). Connection summaries carry the credential pair. Required audit rows `credentials.login.stored/replaced` before anything is stored; no username or password in any response, log, audit row or exception (proved by tests). Docs: `docs/secrets.md`, `docs/audit.md`, `docs/local-development.md`, threat note `docs/architecture/threat-models/credential-logins.md`.

## 2026-11-25: Agent execution performance (merged, migration 0064)

- **Merged 2026-11-25 with owner approval after the owner's side-port run:** a Web Navigator run took 41 s (was 2 min 42 s), 62,325 input tokens of which 49,217 were cache reads (was 161,653), 9 model calls (was 12), $0.21 shown (was $0.53; still over-stated because tenant price tables charge cache reads at the full input rate). At merge, the tests that create scratch databases (two LlmGateway migration classes and the AgentRunner relational wizard end-to-end test) became opt-in with `[ScratchDatabaseFact]` (`AGENTPLATFORM_ALLOW_SCRATCH_DATABASES=1`), so no default run creates a database.
Prompt caching in the LLM Gateway (Anthropic `cache_control` on system, last tool and last message block; cached tokens parsed, recorded in `observability.CostLedger` and priced at 1.25x write and 0.10x read; OpenAI cached tokens read), cache counts carried to the Runner adapter, Harness `TokenUsage` and the run steps API (`cacheReadTokens`, `cacheWriteTokens`). Tool-result windowing in the Harness (agent mode): all but the newest N tool results (default 3, per version and tenant settings, 0 = off, 0 to 50) over 600 characters become a one-line, value-free summary in the prompt only; recorded tool calls keep full results. Fewer wasted browser turns: only strictSelector targets offered (stored for new or re-saved tools, applied at send time for existing ones), `get_text` and `extract_table` steering sentences. Benchmark: a 12-iteration, 15-call transcript sends 39.6 percent of the characters with the default window (about 162k to 64k estimated tokens). Backend only; no Console field for the window yet. Follow-ups: Console field for the window; owner to measure wall time and cost on the demo lab.

## 2026-11-25: Run readability (phase A) merged
Merges `feat/run-readability` (no migration). Run page: header totals (steps, agent steps, model calls, cost, duration), a collapsible Issues list (one per row, grouped with occurrences, Go to step / How to fix / Show full), and a Steps tab (newest first, Problems only / Kind / search filters, pager, live refresh, display names with ids in brackets, kind End for terminal nodes, expandable rows with agent metrics and nested tool calls). The shared JSON viewer decodes JSON inside strings, folds long arrays, searches, copies and offers Show as stored. New routes `GET api/v1/runs/{runId}/steps`, `.../steps/{nodeId}/payload` and `.../tool-calls/{index}/payload` under the existing run access rules and masking; the old step drawer and its 8,000-character cut are unchanged. Owner-tested on side ports; revision 1 for collapsible sections, themed headers, display names, header bands and the Not saved attribution. Merge fix: the new routes added to the persona route matrix; the route normaliser treats numeric segments as parameters. Full suites at merge: Gateway 1343 (1 load-only, passes alone), Console 2374 and build. Phase B (follow-up): per-kind panels for Tool, Rule/Decision, Transform and Approval; remaining raw-JSON screens to the viewer; Runner records tool calls at most 50 per step and 2,000 characters each (Show full cannot go past that); metrics not recorded today (tool-call duration, model vs tool time, near-limit rules, sub-agents); ARTIFACT_WRITE_FAILED wording.

## 2026-11-25: Run readability phase A, backend (not yet merged: branch `feat/run-readability`)
Paged `GET /api/v1/runs/{runId}/steps` (structured step records, issues, header totals, filters by problems, kind and text) and full-payload routes per step and per agent tool call, all under the existing run access rules and secret masking, with no 8,000-character cut for Show full. New `RunStepsService`, `RunHistoryParser.ExtractAllSteps` (one pass), `SqlRunLedgerReader` (one ledger read per request) and a shared `RunPayloadCleaner`. Follow-ups: UI (phase A frontend), per-kind panels and JSON viewer rollout (phase B); not recorded today: per-call duration, refusal reason, model versus tool time, sub-agents, near-limit rule results.

**Phase A, Console (UI):** the shared `JsonView` now decodes string values that hold JSON (nested, up to 4 levels, 200,000 characters each, with a small "decoded" chip and a "Show as stored" switch that returns the exact original text), folds arrays longer than 20 ("N more"), copies the as-stored text, searches with a match count and marks the Gateway masking placeholders; every existing user benefits. The run page has header totals for every run (a run with no agents shows 0 and $0.00), an Issues list (Go to step, How to fix, Show full) and a Run / Steps tab strip; the Steps tab is a filtered, paged, live-refreshing grid with expandable rows (inputs and outputs, Show full, agent facts and nested tool calls, newest first, first 5 then Show all) in `features/runs/steps`. New `IRunStepsClient`. Not shown because not recorded: per-call duration, refusal reason, model versus tool time. Phase B: per-kind panels and JsonView rollout to the remaining raw-JSON screens.

## 2026-11-25: Starter agents phase 2 merged
Merges `feat/starter-agents-2` (migrations `0062_Connectors_ApproverPublishesConnections`, `0063_Agents_TemplateIntendedTools`). Data Fetcher (1 to 5 approved SQL Server connections, their read tools) and Web Navigator (one Browser connection, 8 browser tools plus 2 secure sign-in tools from a Credential asset) are usable through Use template, owner-tested end to end on the demo lab (166 POs and 175 goods receipts read; 20 portal invoices read across 2 pages after signing in). Connection approval fixes: the submitter or a tenant Admin replaces their own awaiting-Discover submission (no withdraw dead end); the approval panel says why Approve is off for this user and who can approve; connectors.publish holders see Connections read-only; the Approver persona publishes connections. A template agent cannot publish while its tools are Draft (409 TOOLS_NOT_PUBLISHED / TOOLS_NOT_IN_DRAFT). Connection base URLs accept http in Development (Connectors:AllowInsecureHttp, forced off elsewhere). Browser engine: open_browser without a url opens the connection's start page; relative addresses resolve against the start URL. Merge fix: two ConnectorOperationsCatalogTests no longer assume seed schema versions a Runner may bump on the shared test database. Full suites at merge: AgentRunner 979, BrowserEngine live 388, Broker 258, CredentialHosts 132, RelationalEngine 716, IdentityAccess 52, AgentCatalog 826, Gateway 1292 (2 load-only, pass alone), Console 2333 and build. Follow-ups: tool schema should offer only supported target kinds (fuzzySelector wasted calls); free-text redaction masks invoice amounts; a count/summary read operation for SQL; isolate catalog tests from start-up registration; the 300-tool reuse limit; Data Fetcher row-limit wording.

## 2026-11-25: Starter agents phase 2, revision 1: connection approval dead ends (not yet merged: branch `feat/starter-agents-2`)
- **Resubmit replaces an awaiting submission.** When a connection's Pending submission is waiting for Discover (or changed since it was submitted), its submitter or a tenant Admin can submit again: the old one becomes Superseded and the new one Pending in one transaction under the connection lock, with a required Withdrawn audit record (reason `REPLACED_ON_RESUBMIT`) and the usual Submitted record. A READY submission is never replaced; anyone else gets 409 `SUBMISSION_ALREADY_PENDING` naming the submitter (display name only).
- **Approve explains itself.** Both submission views (`GET /api/v1/connections/submissions/{id}` and `GET /api/v1/connections/{id}/submission`) carry `approval: { canApprove, reasonCode, reason, eligibleApprovers, noEligibleApprover }` for the caller. Codes: `CAN_APPROVE`, `NOT_PENDING`, `NO_PUBLISH_PERMISSION`, `CONTRIBUTOR`, `AWAITING_DISCOVERY`, `CHANGED_SINCE_SUBMITTED`, `NO_ELIGIBLE_APPROVER`.
- **Console (revision 1):** the approval panel shows the server's `approval.reason` beside a disabled Approve and "Who can approve: <names>" below it (the reason alone when nobody can); submitting again after Discover no longer needs a withdraw and a 409 `SUBMISSION_ALREADY_PENDING` shows the server's message; Configure > Connections (nav link and route) opens for `connectors.manage` or `connectors.publish`, and a publish-only user gets read-only pages (list, connection, approval panel with Approve; no Add connection, Advanced, edit, Test, Discover, archive, withdraw or Generate tools; `?add=1` shows "You can view and approve connections, not change them."). Help: connections and add-a-connection updated.
- **Security review fixes:** a stale replace id under the lock is 409 `SUBMISSION_CHANGED` (rolls back, Error records follow); a Pending submission the caller may not replace is refused up front with a Denied `Submitted` record and no Granted one; `eligibleApprovers` names go only to callers holding `connectors.publish` or `connectors.manage`.
- **Migration 0062** grants `connectors.publish` to the seeded Approver persona. Approver already held `agents.view`, which is every read the Connections page and approval panel use; `connectors.manage` stays Admin only. Legacy `connector-definitions/versions/{id}/publish` and `connections/revisions/{id}/activate` also admit an Approver now (they still refuse owned objects).

## 2026-11-25: Starter agents phase 2 (not yet merged: branch `feat/starter-agents-2`)
- **Data Fetcher and Web Navigator are usable.** Data Fetcher reads from 1 to 5 approved SQL Server connections. Web Navigator drives exactly 1 approved Browser connection, and can sign in through an optional Credential asset.
- **Backend:** `POST /api/v1/agent-templates/{id}/use` takes `connectionIds` and `credentialAsset` (a name, never a value). The platform attaches exactly the minimum tools per connection, reuses a matching existing tool, and creates the rest as drafts. A wrong engine, an unapproved or archived connection, a missing operation or an unknown asset is refused before anything is created. The summary lists `connectionTools`, the detail lists `exampleInputJson`, and each tool outcome lists its `connectionId`.
- **Console:** the Use template dialog has a connection picker and, for Web Navigator, a Credential asset picker. Min and max are checked before sending. The preview shows the connections needed and the example input. The new error codes have plain messages, and the result names the connection beside each tool.
- **Help:** new pages for Data Fetcher and Web Navigator with demo lab examples (DemoLabErp, and the lab supplier portal). Start from a template is updated.
- **Revision 2 (publish gate):** migration `0063` adds `agents.AgentTemplateTools`, and Use template records the tools it intended (pinned or not). Publishing an agent is refused 409 `TOOLS_NOT_PUBLISHED` (a tool is still Draft) or `TOOLS_NOT_IN_DRAFT` (published but not in the draft), with `tools: [{ toolId, name }]` and a Denied audit. The agent detail adds `intendedTools`; the editor links the tools and pre-selects published ones; the first next step is "Publish these tools first".
- **Follow-ups:**
  - Files and document connections wait for the documents-files engine.
  - Importable example workflows belong to build-ap-demo-lab phase 2.
  - `BrowserToolRules.DeriveSchema` no longer exposes `secureTextRef` to the model. The runtime already refused it.

## 2026-11-25: Setup and getting started merged
Merges `feat/setup-getting-started` (no migration): `dev-services-up` starts the Broker with the Runner key and dev logins from git-ignored `scripts/.logs/dev-logins.json` (created from the demo lab reader; red warning when the Broker would start with none); `dev-broker-with-lab-login.ps1` and `dev-seed-connector-secret.ps1` removed. Dev sign-in lists only the dev seed tenants' users (optional `?search=`). Plain errors for connection tests and run steps, including `LOGIN_NOT_SQL_PASSWORD`. Wizard and connection Test tab: Run test with a login submits the draft automatically (same audited path), then tests. Option 2 (owner): a Draft at a server already approved for its scope may Test and Discover with the login without submitting, audited `ApprovedDestination`; the final second-person approval stays required, and the approver sees "Server already approved". Configure › Connections (`/connections`) holds connections and definitions; Agent Hub keeps Agents, Templates, Tools and Node types; old links redirect. One breadcrumb on connection pages; Shared assets link from a project. Revision cycle 1: AgentRunner tests aligned with Option 2. Full suites at merge: AgentRunner 979, Gateway 1289, Broker 258, CredentialHosts 132, AgentCatalog 786, EmailIntake 159, RelationalEngine 716 (1 load-only), Console 2188 and build. Owner decisions: approved-server testing stays tenant-wide (refine with tenant vs project admin work); SQL instance name in the destination check parked until after the AP milestone; a withdrawn Draft at an approved server still tests (per the rule). Follow-ups: System check page (awaits mockup), SLA sweep writes NO_ADMINISTRATOR denials for tenants without an Admin.

## 2026-11-25: Getting started, backend part (merged with the entry above)
Task A (not merged): a Broker secret that is not exactly username and password now ends the job with the new code `LOGIN_NOT_SQL_PASSWORD` (plain text in `RelationalErrorCodes` and the Console; audit reason stays `SecretShapeInvalid`), and `dev-services-up` warns in red when the Broker starts with zero dev logins. Task B (not merged, Security Engineer review pending): Option 2 in the shared binding rule: an UNSUBMITTED Draft at exactly a destination its scope is already approved for may use the credential for Test and Discover only (audit hostPolicy `ApprovedDestination`); the wizard save response carries `credentialApprovedForDestination` so the Console skips the early submit; threat model section 14 updated.
Part A of `build-setup-getting-started`: (1) `dev-services-up.ps1`/`.sh` start the Broker with the Runner public key and the dev logins from the git-ignored `scripts/.logs/dev-logins.json` (created on first run, seeded with the demo lab reader; helpers `scripts/dev-logins.ps1` and `.js`); `dev-broker-with-lab-login.ps1` and `dev-seed-connector-secret.ps1` removed. (2) `GET /api/v1/dev-auth/users` lists only members of the dev seed tenants (`11111111-1111-1111-1111-*`) plus an optional `?search=` name or email prefix (max 50 matches, 64 characters), so dev sign-in no longer times out on a huge database. (3) Relational login and connection errors (`MessageFor` and the Console wizard words) now name the cause and the fix; codes unchanged. (4) Nav: Connections moved from Agent Hub to Configure > Connections (`/connections`, holders of `connectors.manage`; Advanced tab holds connector definitions and the built-in catalog, email intakes stay on a mailbox connection); old `/agent-hub` connection links redirect; one breadcrumb on connection pages; the Shared page is reachable from Projects (strip on Shared, link on an open project). (5) Option 2 follow-ups: the approver view shows "Server already approved for <scope>"; Option 2 deliveries audit `revisionState` and `submitted`; ConnectionDetail Test submits first when the server is not already approved.

## 2026-11-25: Canvas connectors merged (chunk `build-canvas-connectors`)
Owner-tested on a side-port Console before merge. Owner fixes on the branch: decision diamond points (missing separator), decision lines leave by the corner facing their target, vertical loops run down the left with room in the layout (140 px left margin), Visio-style line hops where lines cross, run view draws taken lines success green instead of the brand red. Full Console suite once at merge.
Console only: no backend, no migration, saved graph unchanged, no new npm dependency.
- **Pass A.** The reusable package `frontend/packages/flow-canvas` (imported as `@flow-canvas`): right-angle routing with rounded corners from side ports, loops routed below the flow, arrowheads aligned with the last segment, dot grid with a Show dots button (remembered per user), Ctrl/Cmd+wheel and pinch zoom toward the pointer (plain wheel scrolls), minimap, drag, marquee, connect and reconnect gestures. A boundary test fails the build if the package imports the Console, `@/` or design tokens. Studio's `GraphCanvas` is now an adapter over it.
- **Pass B.** Decision corners (Yes from the right, No from the bottom; mirrored in vertical layout). Plain-word labels, display only: Yes (green), No (orange), Approved (gold), On error (red, dashed), retry loop (violet); screen-reader names use the same words. The decision's rule on the diamond (`match ≥ 95%?`, "Set a rule" when unfinished, full text in a tooltip). Parallel fork and join drawn as a plus gateway diamond: one line to a shared trunk then into each branch, branches meet on a trunk before the join, one arrowhead; the join shows "waits for all N" and, in run view, "k of N finished". For-each uses the same fan-out. The trunk is a generic `trunk: 'out' | 'in'` option of `routeEdge`. The run view keeps its taken and untaken meaning on the new routing. The connect and reconnect rubber band now ends in an arrowhead.
- **Tokens.** `--color-flow-no` (orange) and `--color-flow-loop` (violet), light and dark, in `design-tokens/tokens.css`; added to `scripts/contrast.mjs` (AA on bg, surface, surface-2 in both themes).
- **Help.** `workflow-studio.md`: line meanings, fork and join, dots and zoom.
- **Pass C (Studio canvas space).** One header row (breadcrumb, name, Draft, info button with project and triggers note, tabs, actions) and one toolbar row (Undo, Redo, + Add node, Connect, direction, Focus, More); the tip floats at the canvas top-left and can be dismissed (remembered per user); Focus mode hides the app nav, app header and page header behind one 44px bar, Esc or Exit focus returns. Shell change: a shared flag `src/shared/hooks/useFocusMode.ts` read by `AppShell.tsx`.
- **Follow-ups.** Obstacle avoidance, snap, draggable bend points and a connector-style switch were left out on purpose. A Yes or No that closes a loop reads "No · retry loop". The Release preview is still a list, unchanged.

## 2026-11-25: Destination simplification merged
Merges `feat/destination-simplification` (migration `0061_Security_RetireCredentialHostsManage`): no allowed-hosts lists anywhere (screens, routes, `credentials.hosts.manage`, config keys and `scripts/dev-allow-hosts.ps1` removed). A credential goes only to the destination of the connection a second person approved (archived and superseded connections stay bound); fixed protections in code (never the platform's own endpoints by resolved address, never cloud metadata, loopback only in Development). Browser secure text types a Credential asset, only on the browser connection's start origin. Owner decision SE-D02 (a): withdraw only by the submitter or a tenant Admin. Revision cycle 3 (owner-approved, tests only): browser live tests moved to the fixed-protections model (`PrivateAddressRefused` inverted to `PrivateAddressNotRefused`). Merge fix: Secrets architecture test exempts the Graph mailbox sign-in. Full suites at merge: CredentialHosts 125, Broker 253, AgentCatalog 786, Toolkit 437, RelationalEngine 701, EmailIntake 159, Secrets 217, BrowserEngine live 381, AgentRunner 975 (2 browser tests needed Chromium, pass), Gateway 1287 (2 load-only, pass alone), Console 2162 and build. Follow-ups: SE-D14 (saving another maker's earliest Draft frees the claim; save paths need the submitter-or-Admin rule), browser navigation timeout reported as BROWSER_RESOURCE_LIMIT (renderer check runs on a navigating frame, `PlaywrightBrowserSession.ExecuteCoreAsync`), SE-D07, SE-D13, 0053 write revoke, refresher first-refresh signal.

## 2026-11-25: Small fixes 1 merged
Merges `feat/small-fixes-1`: an IMAPS front for the demo lab mail server (127.0.0.1:6628, self-signed certificate pinned in Development only), the SLA sweep skips and logs unreadable approval rows instead of stopping, and `scripts/dev-cleanup-test-data.ps1` (AgentPlatformOwnerTest only, dry run by default, `-Apply` to delete test-generated tenants, users and leftover schemas; keeps the dev seed tenants and audit rows). Merge checks (OwnerTest): ApprovalsHitl 96, EmailIntake 156, full AgentRunner 970 of 970.

## 2026-11-25: Console polish part 3 merged
Every left-nav screen in the owner-approved design (header band, attached tabs, filter and table cards), Workflow Studio landing list (canvas opens from it; no project picker or triggers on the canvas page), icons for every step type and key UI, Dashboard failed-runs tile and two hand-drawn charts (`GET /api/v1/dashboard/daily`), Approvals Team tab (`scope=team`), project list counts, Personas grids (users by personas, permissions by personas with levels), pagination on Runs, Queues and the Studio list, one checkbox style and the round help badge.
- **Merge checks (OwnerTest):** ApprovalsHitl 95, full AgentRunner 970 of 970, ProjectsService 69 (one class passed alone), Console 2170 of 2171 (internalOperations passed alone), WebApiGateway: the 14 allowed-hosts tests retired by destination simplification's 0060 on OwnerTest, and TenantSwitcherTests.DevUsers timing out while listing the 64,000 test-generated users in OwnerTest (the cleanup script from small fixes 1 removes them); the route-coverage test now includes the daily route.
## 2026-11-25: Small fixes 1 (not yet merged: branch `feat/small-fixes-1`, chunk `build-small-fixes-1`)
Three independent fixes, no migration.
- **Lab IMAPS.** `demo-lab/imaps-proxy` (new, BCL only) gives the AP demo lab IMAP over TLS on `127.0.0.1:6628`, in front of smtp4dev's plaintext 6626. Self-signed lab certificate generated into `demo-lab/.local/imaps` (git-ignored); the pin is printed by `scripts/demo-lab-up.ps1`. Runner Development `AllowedPorts` gains 6628. Development only. Verified by hand against a side lab (TLS handshake, `LOGIN` OK, `SELECT INBOX`).
- **SLA sweep.** One approval row with an unreadable assignee (such as `any`) no longer stops the whole sweep: `EfApprovalTaskStore` skips and logs it (task id only, once per process). New test with a bad row between two good ones (`SlaMonitorRealDbIntegrationTests`).
- **Cleanup script.** `scripts/dev-cleanup-test-data.ps1`: AgentPlatformOwnerTest only, dry run by default, `-Apply` deletes test tenants and everything under them in dependency order, plus leftover `cf*`/`rs*`/`dtt*` schemas. Audit rows are left (append-only, hash-chained). See `docs/local-development.md`.

## 2026-11-25: Queue consumer merged
Merges `feat/queue-consumer` (head 07b2d6c8, chunk `build-queue-consumer`, approved after two revision cycles; migration `0060_Queues_ConsumerLinks`): Queue trigger, one start-run seam for cron, webhook and queue starts, item outcome from the run, retries, concurrency within quotas, crash recovery, and the email attachment grant for queue-started runs. The release page keeps the new layout and passes the queue trigger options. Also fixes the persona seed test, which missed the Admin `intake.manage` permission added by email intake.
- **Merge checks (OwnerTest):** QueueConsumer 63, QueuesService 52, WorkflowRegistry 301, EmailIntake 156, PlatformApi 90, ApprovalsHitl 94, IdentityAccess 52 (after the persona seed fix), full AgentRunner 969 of 970 (CancellationDtfTests passed alone, 16 of 16), WebApiGateway 1261 of 1276 (the 14 allowed-hosts tests retired by destination simplification's 0060 on the shared OwnerTest, plus one class that passed alone), Console 2112 of 2112 and build.

## 2026-11-25: Test stability merged
Merges `feat/test-stability` (code head 74442cdc; no production code changed). Branch runs on OwnerTest: AgentRunner 970 of 970 and AgentCatalog 782 of 782 in single full runs. Merge check: WebApiGateway 1251 of 1271; 14 failures are the allowed-hosts tests retired by destination simplification's 0060 already applied to OwnerTest, and the other classes that failed (AssetSecretsGatewayIntegrationTests, AuditEventsHttpTests, AuthAndHealthIntegrationTests, DevAuthGatingTests, TenantSwitcherTests) passed alone, 45 of 45.
- **Follow-up:** WebApiGateway still has order or load dependent failures in full runs (this run the classes above; the branch run `PrincipalKindHttpTests`, 8 tests, 401 instead of 403). Next step: one full run with service-auth and vault logs captured. Also a cleanup script for leftover private test schemas (cf*, rs*) on OwnerTest.

## 2026-11-20: Test stability, tests that failed only under machine load (not yet merged)
Chunk `build-test-stability` (branch `feat/test-stability`). Test-only; no production code changed, no migration. Each offender passed alone and failed in full-suite runs on the shared `AgentPlatformOwnerTest` database; the shared causes were fixed first.
- **Shared causes.** (1) `tests/Shared/TestDatabase.cs`: the connection string now carries `Connect Timeout=60` (SqlClient's default 15 s expired on the loaded instance; 22 test projects link this file, a caller's own shorter value still wins). (2) AgentRunner tests: `xunit.runner.json` caps parallel collections at 4 (default one per core, 12 here; almost every class starts a DTF worker and schema, several start child Worker or Broker processes). (3) AgentRunner: new `LoadedMachine.Bound` floors every "give up and fail" wait (worker ready, run parked/finished, approval row) at four minutes, and `InProcessDtfHost` run waits at three; these waits are never what a test asserts. (4) The root cause of the class-setup and "Execution Timeout Expired in AcquireDatabaseLockAsync" failures: DurableTask.SqlServer takes ONE database-wide application lock for every schema create, upgrade and delete, and each is a long run of DDL, so dozens of per-class private schemas (and other suites) queue behind it and any waiter over the 30 s command timeout fails. New `tests/Shared/DtfSchemaGate.cs` (a cross-process lock file) makes the test-side creates and drops wait their turn in managed code; the Gateway's per-test `EnsureDtfSchema` now runs once per process. (5) The test Brokers get one throwaway warm-up request after their port opens (the Runner's Broker client has a fixed 15 s production timeout, and a cold Broker's first request alone could exceed it under load: CONNECT_FAILED / CredentialFailed).
- **AgentRunner.** `RunStatusRecordingDtfTests`, `RunHistoryContractTests`, `ExhaustedLoopIsNotRetriedDtfTests`, `CancellationDtfTests`: DTF schema create/drop in `InProcessDtfHost` now retries three times and teardown is best effort (a failed drop of a private random schema no longer fails the class); run waits floored. `RelationalWizardEndToEndTests`: the admin/seeder connection string had the 15 s default, now 90 s. `ConnectorCredentialDeliveryTests`, `ConnectorCredentialLabEndToEndTests`, `ConnectionTestCredentialTests`, `DraftCredentialedTestTests`, and the test Broker "locked obj" build: new `CredentialBrokerBuild` builds the Broker project once per process under a named mutex shared by both Broker helpers (`CredentialBrokerProcessFixture` ran an unsynchronised second `dotnet build` of the same folder), start-up waits raised to 90 s. `WorkflowReplayTests`: worker-ready and wait bounds floored. `AgentInvokeGoldenPathTests`: the held node waited only 60 s for a release that follows several SQL publishes; now 180 s.
- **WebApiGateway.** `RunStatusRepairIntegrationTests`: per-test private schema create retried, drop retried and best effort, engine wait 180 s. `PlatformAuditSuccessPathHttpTests`, `PlatformHostAuditTests` (503 `audit_unavailable`): test hosts now set `Audit__ChainLockTimeoutMs=25000` in `TestDatabase.ExportToHostEnvironment` (production default 10000 is unchanged; 25 s is the most useful, the store's command timeout is 30 s). `WorkflowStudioCollaboration` audit test: arrange statements now have a 120 s command timeout; the shared `AuditRows.QueryAsync` read has a 120 s command timeout (a plain committed read waits behind in-flight appends on the single audit chain). The Runner test processes (and the Broker and Worker children they start) get `Audit__ChainLockTimeoutMs=25000` too, and the in-process rigs set `Audit:ChainLockTimeoutMs` in their configuration, because a Broker whose audit append waits more than 10 s fails the credential checkout.
- **Not fixed, open for the Architect.** On a memory-starved machine (about 300 MB free of 16 GB, `sqlcmd` itself failing with "delay in opening server connection") four suites at once made every class slow; the remaining intermittent failures seen only in that state were `DraftCredentialedTestTests` (CONNECT_FAILED / CredentialFailed: the Runner's Broker client and the Platform calls have a fixed 15 s production Polly timeout, and `ConnectionTestWorker` turns any unexpected exception into CredentialFailed), `ConnectorCredentialLabEndToEndTests` (a lease left outstanding when the revoke call timed out) and `RelationalWizardEndToEndTests` (a product store command hit its 30 s timeout). These need either a quieter machine or a production timeout setting that tests can raise; both are outside a test-only chunk.
- **WebApiGateway vault login (revision 1).** `DevAuthGatingTests`, `TenantSwitcherTests`, `StudioRoutePermissionTests` failed with "The secret vault did not answer in time" (the adapter's 10 s per-request default expired on a cold host start; Development hosts also inherit the process-wide vault variables). `tests/Shared/LoopbackVault.cs` now sets `Secrets__RequestTimeout=00:01:30` and serves each request on its own task, always completing the response.
- **AgentCatalog.** `CatalogTestSupport.ExecAsync`/`ScalarAsync` and the shared HttpApi seed retry on deadlock (1205) or command timeout (-2), up to four attempts, with a 120 s command timeout.
- **WorkflowRegistry.** `PromotionServiceIntegrationTests` now arranges the Runner-registered HttpApi `request` operation itself (shared idempotent seed, linked into the test project), so it passes on any migrated database in any order.
- **AgentToolkit.** `ShapeBombs_AreRefusedQuickly`: warm-up run, best of three timed runs, bound 5 s (an unbounded walk of the shape takes far longer); the timing check stays.
- **Console.** `internalOperations.test.tsx`: first-render waits use a 15 s timeout instead of testing-library's 1 s default.

## 2026-11-20: Console polish part 2b merged
Merges `feat/console-polish` (part 2b, Console only): connection Withdraw submission, Continue setup that resumes the wizard at Discover, a Discover action on Readable items, and Submit blocked while only the discovery placeholder exists; list pages with a white header card and white table and filter cards; one select style for every dropdown (the read-only flat look now applies to text inputs only, since browsers match :read-only on every select). Owner tested on a side-port Console before merge. Merge check: Console vitest 2103 of 2103 and build.
- **Chunk complete:** `build-console-polish` parts 1, 2a and 2b are on master. Open: unique agent names within a project (owner decision); nav review findings (duplicate Agent Hub / Connectors crumbs, "Connections" inside the Connectors tab, Projects shared page without a menu entry).

## 2026-11-21: Console polish part 2b (not yet merged; branch `feat/console-polish`)
Console only. Connection gaps from the owner test: Withdraw submission wording and confirm, Continue setup reopening the wizard at Discover (`?add=1&resume=<id>`), a Discover button on Readable items, and Submit refused while only the `pending_discovery` placeholder exists ("Choose at least one table or view in Discover"). List pages: white page header and `.table-card` tables. Nav check findings (no structure change): duplicate crumbs in `ConnectionDetail` `connectionCrumbs`, redirect-only `/queues` and `/assets`, `projects` and `projects/:projectId` share a page. Follow-up: test a resumed draft with every item unticked.

## 2026-11-20: Console polish part 2a merged
Merges `feat/console-polish` at `1f223691` (part 2a): the tool editor, connection detail, release workflow, run and project pages in the detail-page layout (breadcrumb, header with status chip and actions, attached tabs, Details card); plainer wizard copy and a short Review summary. Console only. Merge check: Console vitest 2096 of 2096 and build. Owner tested on a side-port Console before merge. Next: part 2b (list pages, nav check) when the owner asks.

## 2026-11-20: Console polish, simplicity first (not yet merged; branch `feat/console-polish`)
Chunk `build-console-polish`, Console only, no migration. Owner: "ui on light mode looks very plain", "its not simple enough, it is complex".
- **Achieved:** a light theme with depth and real disabled states (tokens only); shared `StatusLine`, `StickyActionBar` / `GuardedButton`, `Section` / `CollapsibleSection`; the agent editor in six tabs under one status line with a sticky Save draft / Publish bar; schemas as a field list covering `$schema`, `title`, `additionalProperties`, `pattern`, `minLength`/`maxLength`, `minimum`/`maximum`, `enum`, `$ref`/`$defs`, `anyOf`, nullable types and untyped fields, with unedited keywords kept in order; the same pattern on the tool editor and connection page; purpose lines on Runs, Approvals and Environments.
- **Tests:** every shipped template's schemas open in the list and write back identical JSON; status line and sticky actions for no draft, draft unsaved, draft saved, waiting for a second person and published (agents) and the connection equivalents; contrast numbers for both themes (`tokenContrast.test.ts`, `node scripts/contrast.mjs`).
- **Follow-ups:** nav decisions for the owner (Templates beside Agents, Users beside Personas, Queues placement); a schema `$ref` is kept but not edited as a shared definition; Studio's Map Data node still uses the Form / JSON switch.
## 2026-11-20: Console polish part 1 merged
Merges `feat/console-polish` at `73674cd5` (chunk `build-console-polish`, part 1, owner-approved mockup): light theme with a cool grey page and white cards (beige removed), left nav with clear category headings and icons identical in light and dark, underline tabs as the default on every tabbed page, and the agent page as its own page (breadcrumb, white header with status chip and actions, attached section tabs, Details panel, schema field list with JSON under Advanced). Agent rename and description edit: `PATCH /api/v1/agents/{agentId}` (agents.manage, audited as catalog.agent.updated; the agent ID, project, owner and versions never change; no migration). Contrast: ink-muted #636A76 and control borders #858C97 meet WCAG AA.
- **Merge checks (OwnerTest):** Console vitest 2046 of 2046 and build; AgentCatalog 777 of 782 under load, the 5 failed classes passed alone (43 of 43); WebApiGateway 1248 of 1271, after re-runs 14 still fail, all in CredentialScopesHttpTests, PlatformAuditHttpTests.EveryAuditedUserRoute and ConnectionWizardHttpTests.CredentialLine: they test the allowed-hosts routes that `feat/destination-simplification` retires, and fail only because that branch has already applied its 0060 migration to the shared OwnerTest database. Not caused by this branch.
- **Next:** part 2a (detail pages) and 2b (list pages, nav check). Open owner decision: unique agent names within a project.
## 2026-11-20: Queue consumer, revision cycle 2 (branch `feat/queue-consumer`, not merged to master; chunk `build-queue-consumer`)
Security re-review follow-ups (threat note section 10b).
- **Item writes tied to the claim:** new `IQueueConsumerOperations.CompleteClaimAsync / FailClaimAsync / ReleaseClaimAsync(.., claimedAtUtc)` add `StartedAt = claim time` to the UPDATE; every consumer-cycle path passes the link's `ClaimedAt`; a stale write is a logged no-op. `FinishedItemRun` carries `ClaimedAtUtc`.
- **Undispatched Queued run:** a pre-dispatch refusal or deferral leaves the claim and link in place when the run is still Queued (new `IQueueRunLinkStore.IsRunStillQueuedAsync`); the engine check finishes it.
- **Migration 0060:** adds `DENY INSERT` on `intake.MessageArtifactGrants` to `runner_restrictions` (applied by hand to AgentPlatformOwnerTest as well); `IntakeGrantMigrationTests` updated to the new design.
- **Tests:** audit failure as `AuditWriteException` answers 503 and rolls back; architecture scan for `PresetRunId =` / `PreDispatch =`; known limit: a failed disable's pipeline Error row is typed `enabled`.

---

## 2026-11-20: Queue consumer, master merged in (branch `feat/queue-consumer`, not merged to master; chunk `build-queue-consumer`)
Master (platform audit `12b0d1e9`, email intake `81405543`, migration 0059) merged into the branch. Migration renumbered to `0060_Queues_ConsumerLinks.sql`; the last migration on the branch is `0060`. Service account ids do not collide (queue-consumer `...0003`, email-intake `...0005`).
- **Conflicts and how they were resolved:** `StartRunRequest` (both sides added a caller-chosen run id: kept master's `PresetRunId`, the queue consumer and its start seam now use it, plus the new optional `PreDispatch`); `WorkflowRunService` (master's `IntakeMessageId` and `PresetRunId` kept, hook added); `InProcessWorkflowRunTrigger` (kept the branch's delegation to the one start seam and re-added master's `workflows.trigger.fired` audit around it: a Denied row with `PermissionMissing` or `TRIGGER_NOT_ENABLED` from `TriggeredRunDeniedException`, a Granted row with the run id); `Program.cs` (both compositions kept); `TriggerAdminEndpoints` (see below); solution, `test-guide.json` and this log (both sides kept). `StartRunRequestRunIdArchitectureTests` now allows `PresetRunId` in `TriggeredRunStarter` and the email intake starter and `PreDispatch` in the seam alone.
- **Audit declarations:** create, update, enabled and delete trigger routes declare `[Audited]` with `triggers.trigger.created|updated|enabled|deleted` (the enabled route declares `enabled` and writes `disabled` too); the handlers set `Handled` after their own transactional write, so the pipeline adds no second row. Master's `workflows.trigger.created` and `workflows.trigger.enabled-changed` are retired (one row per action, not two); the success-path audit test and `docs/audit.md` follow. No `[NotAudited]` route, so the reviewed list is unchanged. 401 and 403 never reach the handlers, so the gateway-wide `access.*` rows do not double-record the Denied rows.
- **Email attachment grant (threat note QC26 to QC31):** new Gateway seam `IRunPreDispatchContributor` (`StartRunRequest.PreDispatch`, `TriggeredRunStart.PreDispatch`), invoked by `WorkflowRunService` after the run row is committed and before dispatch; a throw cancels the Queued run and nothing is dispatched. Consumer side: `IQueueItemRunStartHook` (cycle) with refusal (`RunPreDispatchRefusedException`: item failed with the code) and deferral (`RunPreDispatchDeferredException`: claim released, no retry) handling. Host: `QueueEmailArtifactGrantHook` (message from `intake.Messages.QueueItemId` via the new `IQueueItemMessageLookup` in EmailIntake, permission `svc.intake.grant-artifacts`, required audit `intake.artifact-grant.created`, then `IMessageArtifactGrantStore.GrantAsync`). Migration 0060 adds the permission (queue-consumer only) and `DENY UPDATE, DELETE` on the grants to `platform_api_restrictions`.
- **Tests (AgentPlatformOwnerTest):** see the report of this step in the ledger; new classes `QueueEmailGrantHostTests` (7), additions to `CycleFakeTests`, `WorkflowRunServiceTests`, `QueueConsumerAccountTests`.

---

## 2026-11-20: Destination simplification, backend (not yet merged: `feat/destination-simplification`)
Chunk `build-destination-simplification` (owner, urgent). Threat model update recorded in `docs/architecture/threat-models/connection-wizard.md` section 13 and `browser-engine.md`.
- **Achieved (backend):** no in-product host lists. A credential goes only to the destination of the connection revision a second person approved (Broker probe and run leases, Runner definition calls, connection tests, relational and mailbox logins); a Draft only after submission and only for its own destination (D1); run leases without a connection refused for Relational, mailbox, browser and connection-referenced scopes (D2); fixed protections in one shared class (platform endpoints, metadata and link-local, loopback and named instances only in Development, D3). Removed: the allowed-hosts routes, `credentials.hosts.manage` (migration 0061), `ConfigurationCredentialHostPlatformList`, `scripts/dev-allow-hosts.ps1` and the dev `RelationalEngine` keys; the retired `AllowedServers`/`AllowedPorts`/`AllowedHosts` keys are ignored and logged once. The Runner composes the Toolkit with its own environment; a SQL Server Draft can be submitted before Discover (approval still needs a table).
- **Owner's path:** a SQL Server connection to `localhost\SRI`:1433 with a vault login can be submitted, tested, approved by a second person and read from a run on a fresh Development checkout with no config edit, list entry or script (proved by `RelationalWizardEndToEndTests` against the real Broker and SQL Server).
- **Browser secure text from a Credential asset (deliverable 4):** `type_into` tools fix `secureTextRef = { credentialAsset, field }`; the store checks the asset at save and under the publish lock (tool's project or shared, Credential type, the connection's pair); the Gateway requires access to the tool's project. The Runner resolves the asset for the run's tenant and project, leases it naming the browser connection (the Broker binds it to the Active revision), types only on the start-URL origin (fixed protection D4; `ISecureTextHostGate` and `ConnectionStartHostGate` removed) and revokes the lease on every path; two new required audit events (`asset-resolved`, `lease-granted`). The retired `{ credentialScope }` shape is refused `SECURE_TEXT_ASSET_REQUIRED`, not mapped. `BrowserEngine:AllowedPorts` retired. No migration.
- **Architecture fix:** `RelationalEngine.Domain` references nothing again; `DatabaseTargetPolicy` moved to `RelationalEngine.Application` (which, like the Broker and email intake Application layers, references the shared `CredentialHosts.Domain`).
- **Master merged (2026-11-25):** queue consumer, test stability, console polish 1/2a/2b, nav decision and the lab Broker script. Two text conflicts (this log; `RelationalWizardEndToEndTests` keeps no server list and takes master's audit chain lock timeout). The migration is renumbered `0061_Security_RetireCredentialHostsManage` (the OwnerTest journal row renamed to match). Console polish 2b refuses submitting the `pending_discovery` placeholder in the UI; the server keeps accepting it (D1) and the submission view now carries `awaitingDiscovery` and `readyForApproval`, so a second person is never asked to approve a placeholder. The sample request and import-by-URL Runner tests are restated for the fixed protections; the test guide gains a `destination-simplification` entry.
- **Follow-ups:** Console (wizard early submit and the `awaitingDiscovery` "waiting for Discover" state, refusal wording, help pages, removing the allowed-hosts screen, the Credential asset picker on the browser tool editor); N5 (frame-origin race); live BE-C19 run with `chromium-1255`; full suites at merge.
- **Revision cycle 1 (2026-11-25, Security Engineer and QA findings):** archiving the Active connection no longer frees an approved scope (SE-D01, blocking): a Draft is delivered only at one of the scope's bound destinations, which are the destinations of every ever-activated revision of the scope (Active or Superseded, any connection, archived included) plus earlier open claims of other Drafts ("first claim wins until approval", SE-D02); before a scope's first submission or approval the first submitter can still test at their own destination (owner decision pending, threat model section 14 R-D5). The platform's own endpoints are refused by resolved address and port too (SE-D05, `PlatformEndpointAddressRefresher`, HTTP, browser proxy and mailbox, SE-D08); IPv4-translated and local-use NAT64 addresses are unwrapped (SE-D06); the fixed protections read the environment from `IHostEnvironment` only, else Production (SE-D04); a Browser connection's `outboundHosts` is marked deprecated and ignored in the definition, the Console and the help page (SE-D03); every probe lease response carries `approvedServer`/`approvedPort`. Tests: real-reader archive, superseded, open-claim and withdraw cases, relational and mailbox server/port changes and Graph's fixed host; Broker twins (archived scope, relational and mailbox Draft at another server, browser start-URL destination, shared scope); one AgentRunner relational negative (no lab database); an architecture test that no source reads a retired list.
- **Revision cycle 2 (2026-11-25, Security Engineer SE-D09 to SE-D11):** cycle 1's merge of earlier open claims into the matchable set let a refused claim make a later one deliverable (SE-D09, blocking: on an approved scope a second Draft at evil rode on a first, refused one; on a fresh scope claim a, claim b refused, claim b again delivered). The reader now returns two separate sets: the scope's CURRENT approved destinations (each connection's Active revision, archived included) and other revisions' open claims with their times. Once a scope was ever approved, a Draft is delivered only at a current approved destination and claims are ignored; a Superseded destination is retired and refused (SE-D10). On a fresh scope only the earliest claim's destination is delivered (a tie with different destinations refuses all). `PlatformEndpointSet.IsPlatformAddress` compares every IPv4 form an IPv6 address may carry, so NAT64 and IPv4-compatible spellings of a platform endpoint are refused (SE-D11). Tests: both reviewer scenarios as refusals, tie, later claim at the earliest destination, archived connection's last Active destination, Superseded destination refused; Broker twin of the approved-scope scenario.
- **Deferred by the Security Architect:** SE-D07 (supersede triggers on the details tables), revoking writes on migration 0053's deprecated tables, and a first-refresh signal for `PlatformEndpointAddressRefresher` (before the first resolution completes only the literal endpoints are matched by address).


## 2026-11-20: Audit, tenant Admin view without the reported caller host
Owner decisions on the two open audit questions: tenant Admins no longer see `CallerHostReported` (JSON and CSV; it names a platform Runner host until tenant machines exist under ADR 0005; the column stays in the store for platform operators), and `TokenIssuer`/`TokenAudience` stay visible. Tests: Audit 96; WebApiGateway audit filter 70 of 72 under load, the 2 failed classes plus the export test passed alone (24 of 24; failures were audit-write timeouts while another chunk used the shared OwnerTest database).

## 2026-11-20: Platform-wide audit and email intake merged
`12b0d1e9` merges `feat/platform-audit` (chunk `build-platform-audit`, approved after two revision cycles; no migration). `81405543` merges `feat/email-intake` (chunk `build-email-intake`, approved after two revision cycles; migration `0059`). The seven mutating intake routes carry `[NotAudited]` with the reason that the intake service writes its own audit records, and the audit architecture test's reviewed list includes them.
- **Merge checks (AgentPlatformMerge):** Audit 96, EmailIntake 156 (real IMAPS), CredentialHosts 119, CredentialBroker 247, QueuesService 45, ApprovalsHitl 94, AgentToolkit 452, Artifacts 39 (1 skipped), PlatformApi 58, Console vitest 1942 and build. Full AgentRunner 968 of 970, the 2 failed classes passed alone (11 of 11). AgentCatalog 729 of 780 under load, the failed classes passed alone (175 of 175). WebApiGateway 1258 of 1267: the failed classes passed alone except the audit architecture test, fixed in the merge (7 of 7 with intake isolation). WorkflowRegistry 285 of 288: three promotion tests need a Runner-registered HttpApi connector and fail on a brand-new database before the AgentRunner suite has run; they passed (25 of 25) afterwards. Not a merge defect; with the shared OwnerTest database it does not arise.
- **Open owner questions:** tenant Admins see `CallerHostReported` (recommended: hide until tenant machines exist) and `TokenIssuer`/`TokenAudience` (recommended: keep).
- **Follow-ups:** the queue consumer writes the attachment grant for queue-started runs; IMAPS on the lab mail server; Microsoft 365 stays off (stub-tested only); an audit viewer screen; tidy older status lines that say audit is not wired; promotion tests should register the HttpApi connector themselves.

## 2026-11-20: Platform-wide audit (merged at `12b0d1e9`)
Chunk `build-platform-audit`, threat note `docs/architecture/threat-models/platform-audit.md`. No migration.
- **Achieved:** every security-sensitive Platform API action is audited through `IAuditWriter`, granted and denied, by declaration (`[Audited]`/`[NotAudited]`) with an architecture test over the real host's endpoints and a `platform.request.unaudited` fallback row; every 401/403 is audited (coalesced, deferred); required writes fail closed with 503; the audit read API gains `projectId`/`principalType` filters, the CC-F08 tenant projection and an audited CSV export; trigger fires and SLA escalations are audited; the called endpoint is now the route template (no names from path segments).
- **Review cycle 1 (security findings PA-F01 to PA-F12, QA-01 to QA-11):** anonymous rows queued and coalesced, never inline (PA-F01); `[unmatched]` route marker (PA-F02); `REQUIRED_NOT_PREWRITTEN` (PA-F03); required `runner.asset.secret-bound` in the Runner, fail closed (PA-F04); a separate authenticated lane and budget in the deferred queue (PA-F05); `BadHttpRequestException` and unreached 4xx as Denied declared rows (PA-F06); harvesting limited to route, query, body and form parameters, export typed columns explicit (PA-F07); fact text identifier-checked (PA-F08); asset id instead of the name digest where an id exists (PA-F09); the webhook's proven tenant (PA-F10); PA-F11 documented; deferred `AUDIT_WRITE_FAILED` rows (PA-F12). New tests: success paths of every audited area over the real host, approvals, review fixes, every `Required` endpoint from `EndpointDataSource`, controller-level architecture negatives, queue lanes and session cache, SLA sweep audit, trigger fire, and the Runner's secret binding under real DTF.
- **Review cycle 2 (security re-review PA-F13 to PA-F16, QA-12 to QA-15):** `ProviderApiKey` guard rule for LLM provider key prefixes (PA-F13); class doc comments restored (PA-F14); the Runner's asset source requires `IAssetSecretBindingAudit` at composition, proven over the Worker's own registrations, and a composition without it fails to resolve (PA-F15, QA-13); PA-F16 accepted and documented; the first-seen test closes coalescing windows before reading and fails if the once-per-token mark is removed (QA-12); `RunIdOf` unit tests (QA-14); the route sweep drains the deferred queue before looking for the fallback row (QA-15).
- **Follow-ups:** a Console audit viewer, owner questions Q1 and Q2 of the threat note.

## 2026-11-20: Email intake, review fixes cycle 2 (merged at `81405543`; `f128f4a7`)
Chunk `build-email-intake`, revision cycle 2 of 2. Findings EI-R11 to EI-R14 and QA-N1 to QA-N4 (threat model section 12.3 has each resolution). No migration change.
- **Fair dispatch across tenants (EI-R11):** the outbox is listed round-robin by tenant. A tenant at its run quota has all of its workflow-bound Stored messages deferred in one update, so a large backlog in one tenant can no longer stop delivery for the others.
- **No undispatched runs behind Delivered messages (EI-R12):** if a run of the message exists but never reached the engine, the intake run starter claims and dispatches it before the message is marked Delivered. If that dispatch fails too, the message stays Stored and is retried. Platform follow-up: there is still no sweeper for runs that HTTP or trigger starts leave undispatched.
- **Audit (EI-R13):** the quota is checked before any record is written, so a waiting tenant writes nothing. The record before delivery is now `intake.message.delivery-attempted`, and `intake.message.delivered` Granted is written only after a real delivery.
- **Rate counters (QA-N4):** the Runner's per-tenant counters take an application lock, so concurrent first consumes of a window neither race nor over-grant.
- **Tests:** a 650-message backlog at quota against one other tenant, fairness without a quota, round-robin order, no audit while waiting, quota hit at start, the backoff rule and two failures in the database, the real starter at quota and with undispatched runs (on the real Platform API host), host composition of the intake seams, cycle and dispatcher running together on 20 GreenMail invoices, and 20 concurrent rate consumes.

## 2026-11-20: Email intake, review fixes cycle 1 (merged at `81405543`; `db4ccfd9`)
Chunk `build-email-intake`, revision cycle 1 of 2. Findings EI-R01 to EI-R10 and QA-B1 to QA-L5 (threat model section 12 has each resolution).
- **Mailbox credentials go only where the Broker decided (EI-R01):** intake cycle and mailbox job leases carry the approved server and port; the Runner refuses anything else (`HOST_MISMATCH`, lease revoked, audited `ApprovedServerMismatch`). Mailbox jobs store a snapshot of the revision's details when they are requested, and both the Runner and the Broker use it.
- **Dispatcher (QA-B1, EI-R02, EI-R03):** the outbox lists only messages of Running intakes; a failure affects only its message (backoff in `intake.Messages.NextDispatchAt`); a tenant at its run quota waits without stopping other tenants; `execution.RunHistory.IntakeMessageId` is unique, and the run starter never releases its reservation once the run row exists. The delivery audit is written before delivery, naming the item or run id (`StartRunRequest.PresetRunId`, in-process callers only).
- **Routes (QA-H2, EI-R04):** intake routes check that the project exists in the tenant (`IProjectReader`) before the membership policy; the details save and the mailbox job requests are audited.
- **Other:** intake cycle leases have their own Broker cap (`IntakeCycleMaxPerTenantPerHour`, 360; EI-R06); Graph hosts are pinned outside Development (EI-R05); IMAP connect and the credential source clean up on cancellation (EI-R08); unreferenced intake attachments expire after 24 h (EI-R09); the artifact readers check `IntakeMessageId` explicitly (EI-R10); commits and settles of one intake are serialised (no deadlock between two Runners).
- **Tests:** the worker and the dispatcher over the real SQL lease (barrier start, killed session), crash after commit in Keyword and Move mode, failure paths over a scripted mailbox, provider ids, the PDF-only allow-list, the coalesced audit, frozen clocks, the run starter and the service permission on the real Platform API host, isolation of all twelve routes over HTTP, a third person's details save then refused as approver, Broker mailbox job refusals and edit race. The EmailIntake test assembly now runs its classes one at a time.
- **Migration:** still `0059_Intake_EmailIntake.sql` (idempotent; a database that already journaled it must be recreated, or have the script re-applied by hand).

## 2026-11-20: Email intake, Console part (merged at `81405543`)
Chunk `build-email-intake`, UI. No server change; the Console now has every screen the API was built for.
- **Mailbox in the connection wizard:** a `mailboxAdapter` plugs into the per-type adapter seam (which became generic over its details record and carries a few wording facts: Details note, credential noun, Review note, hides the "Will read" row). Details draw from the card's schema (IMAP server, port, security of implicit TLS or STARTTLS only, mailbox login by scope name, target type `Mailbox`); the protocol is not a field, because the card does not say whether Microsoft 365 is available, so the Console offers IMAP and says Microsoft 365 is not available yet. Test and Discover run the mailbox jobs (`useMailboxJob`, `MailboxPanels`) with plain-language results per code, the server's capabilities (keywords, MOVE) and the allowed-hosts hint for `HOST_NOT_LISTED`; folder names are drawn as text. A `mail` and a `mailbox` glyph join the icon registry.
- **Email intake tab** on a mailbox connection (Agent Hub > Connections > Email intake; the project is held in the URL, with a picker when none): list of the intakes that read this connection, status in words, last check counts, paused reason with what to do, Start, Stop and Delete (both confirmed), Edit, create and edit form (folder, keyword or move, filters with the "not security" note, poll 60 to 86,400 s, 1 to 50 per check, attachment kinds, a queue or workflow of the same project), all gated on `intake.manage`, and the recent messages table (state, reason in words, sender domain, received, attachments accepted and refused, link to the run or queues). A mailbox connection's Details tab edits the Draft's details and freezes the rest; its Test tab runs the mailbox test.
- **Email as plain text:** `QueueItemEmailView` renders a `source: "email"` payload as text only (no HTML sink, no anchor, no auto-linking, an untrusted note, a possible-duplicate badge and a neutral sender-authentication badge, attachments with a download through the artifact route named from the id, refused attachments with reasons). It is shown in the run input on the run detail page; the queue item list has no content view (no route returns item content), so the view is ready for one.
- **Shared changes:** `ApiError` also reads an ASP.NET validation problem (`errors: { field: [code] }`) into its `errors` list; a select field with a default no longer offers an empty "None" option; the `intake.manage` code joins `PERMISSIONS`; the new `IIntakeClient` joins the client provider.
- **Help:** new page "Start a workflow from an email inbox", and "Add a connection" gains a Mailbox (email) section.
- **Tests:** Console vitest and build green (counts in the chunk report).

## 2026-11-20: Master (connection wizard, browser engine) merged into `feat/email-intake` (merged at `81405543`)
Chunk `build-email-intake`. The intake migration is renumbered `0059_Intake_EmailIntake.sql` (after the browser engine's `0056`–`0058`).
- **Artifacts, one content-type rule for both sides:** `ArtifactContentTypes` keeps the browser engine's five types (JSON, PNG, JPEG, zip, octet-stream) for every artifact and adds PDF, TIFF, CSV and XLSX for artifacts owned by an intake message only. The table CHECK in `0059` says the same (binary collation; it replaces `0058`'s and the draft's), the writer refuses an intake-only type without an intake owner and checks the TIFF and XLSX signatures too, and the download route serves the stored type with the extension from `ArtifactContentTypes.Extension` (still an attachment with nosniff, no-store and sandbox; traces stay Admin only). `ArtifactWriteRequest`, `NewArtifactRow` and `ArtifactMetadata` take `ContentType` before the new `IntakeMessageId`.
- **Kept from both sides:** the browser's revision rules and credential target in `ConnectionContentChecker` next to the Mailbox branch; the Relational and Mailbox branches of `EngineManifestValidator`; the Relational provider map plus the Mailbox providers in `SqlRegisteredEngineSource`; case-insensitive Relational matching (WS-F01) plus the Mailbox rules in the credential host normaliser and rules; `read_document` refuses PNG, JPEG and zip artifacts (an image attachment included) before reading any byte.
- **Tests:** the wizard HTTP class pins its engine set (QA-B01), so `MailboxWizard_OverHttp` pins HttpApi plus Mailbox/imap on its own host instead of writing catalog rows; the Artifacts content-type tests cover the intake-only types on a run row (refused by SQL and by the writer).
- **Merge checks (AgentPlatformEmail, recreated from the merged scripts; a second migration run is a no-op):** EmailIntake 117, Artifacts 39 (1 skipped), CredentialHosts 119, CredentialBroker 244, PlatformApi 47, all passing. AgentCatalog 733 of 780 and WebApiGateway 1201 of 1203 in the suite runs; every failed AgentCatalog class (159 tests, deadlocks and SQL timeouts) and the wizard HTTP class (14) passed when re-run alone, and the run-status repair class (11) passed alone. Full AgentRunner 926 of 957: the failures were SQL timeouts and port collisions (8611, 8843) while another agent ran its own AgentRunner suite on the same machine with under 200 MB of free memory; a clean AgentRunner run is still owed.

## 2026-11-20: Queue consumer (branch `feat/queue-consumer`, not merged; chunk `build-queue-consumer`)
Makes queue items run: a Queue trigger claims items, starts one run per item with the item as input, writes the outcome back, retries, and recovers crashes. Migration `0059` on first write, now `0060` (see the merge entry above). Threat note `docs/architecture/threat-models/queue-consumer.md` (Security Engineer review pending).
- **Backend:** new component `src/QueueConsumer` (Application: the worker cycle, ports, run input, outcome and error-text rules; Infrastructure: lease-guarded hosted service, tenant scope, SQL trigger source). `ITriggeredRunStarter` (Gateway Application) with `TriggeredRunStarter` (host) is the one start path; `InProcessWorkflowRunTrigger` (cron, webhook) now only finds the tenant and calls it. Queues: `IQueueConsumerOperations` (claim within an atomic limit, release without retry, status), `IServicePrincipalPermissionChecker`, `IQueueRunLinkStore`, `IQueueStaleClaimRecovery` (the sweep now reports what it recovered and skips claims that have a run). Registry: `Queue` trigger type, `IQueueTriggerTargets` (queue and tenant ceiling), `ITriggerAudit`, update and delete routes.
- **Design choices:** consumer = new service account `queue-consumer` (least privilege and clear audit attribution; the scheduler account keeps only `svc.runs.start-for-trigger`); consumer id on a claimed item is the trigger id, so the limit counts per trigger and Complete/Fail are confined to the trigger's own claims; the link is a table (`queues.QueueItemRuns`) because an item has many attempts and each needs its run id, trigger and claim time; the link is written before the run starts with a pre-assigned run id so a crash cannot lose it; trigger delete is a soft delete (`DeletedAt`) because run history and the fire log keep foreign keys to the trigger, and it applies to every trigger type; the tenant ceiling is a column on `tenancy.TenantQuotas` beside `MaxActiveRuns`.
- **Finding:** the Runner records a run that ends on a failing terminal node as `Completed` with output `Succeeded=false` (`FinalStatusOf`), so "Completed means the item succeeded" would have marked failed work Successful. The outcome mapper reads the output.
- **Tests (AgentPlatformQueue):** QueuesService 51 (6 new), QueueConsumer 42 (new project), PlatformApi host tests 12 new (end to end, retry to Failed with error and run id through the item read, quota boundary, promotion refusal, crash recovery, two racing cycles, two hosts under the lease, revoked permission, webhook cannot fire a Queue trigger, cross-project and cross-tenant refusal, ceiling, soft delete). Suite totals are in the ledger row.
- **`[Audited]` / `[NotAudited]` declarations for `feat/platform-audit` (done at the merge of master, see the entry above; this list is the original plan):**
  - `POST /api/v1/workflows/{workflowId}/triggers` `[Audited]` (`triggers.trigger.created`, Granted and Denied; Denied reasons INVALID, INVALID_TYPE, LIMIT_ABOVE_CEILING, WORKFLOW_NOT_FOUND, QUEUE_NOT_FOUND);
  - `PUT /api/v1/workflows/{workflowId}/triggers/{triggerId}` `[Audited]` (`triggers.trigger.updated`);
  - `PUT /api/v1/workflows/{workflowId}/triggers/{triggerId}/enabled` `[Audited]` (`triggers.trigger.enabled` / `disabled`; was `[NotAudited]` before);
  - `DELETE /api/v1/workflows/{workflowId}/triggers/{triggerId}` `[Audited]` (`triggers.trigger.deleted`);
  - `GET /api/v1/workflows/{workflowId}/triggers` unchanged (read, `[NotAudited]` as before); `GET /api/v1/queues/{queueId}/items` unchanged (read, now with `lastRunId` and `runAttempts`);
  - the anonymous webhook route `POST /api/v1/triggers/{triggerId}/webhook` is unchanged; a Queue trigger id on it answers the same 401 as any non-webhook trigger.
  - No new route is added for the worker (it has no HTTP surface). Its item events (`queues.item.*`) are written in-process as the `queue-consumer` service principal; the host registers the event types in `QueueConsumerAudit.cs`.
- **Revision cycle 1 (2026-11-20):** Security B1: a trigger create, change, enable or disable and delete now stands only with its Granted audit row (both in one database transaction, `ITriggerAdminService.RunAtomicallyAsync`; a failed Granted write answers 500 and rolls the change back), with host tests using an audit writer that throws on Granted. Also: link joins carry tenant and trigger (N1), architecture test for the pre-assigned run id (N2), account tied to trigger type in the start seam (N3), tests for the per-cycle bounds, replay of one (item, attempt) key, a Queue trigger never firing (N4), startup validation of the options (N5), an already-started answer audits the link's run id (N6). QA: barrier-started racing tests (the claim race test fails when the application lock is removed), Cancelled outcome test, which-items-failed assertions, stable-leadership assertion in the two-host test. **Known test gap (QA-N3):** the Runner's real finalisation of a run is replicated by hand in the tests (`FinishRunAsync`, `SeedRunAsync`), so a change to the Runner's recorder would not be caught by them.
- **Follow-ups for the UI Dev:** Release > Environments `TriggersPanel` (Queue option with a project queue picker and a limit, delete); the queue item detail run link (`lastRunId`) and last error; help pages (Triggers, Queues, and a short "Process queue items with a workflow" section that documents the run input shape above). The exact contracts are in `docs/platform-status.md`, "Queue consumer".

---

---

## 2026-11-20: Connection wizard and Browser engine merged
`a1600ab3` merges `feat/connection-wizard` (chunk `build-connection-wizard`, parts A and B, approved after two revision cycles; WS-F01 fixed before merge at `99198f6a`: the relational target type is matched case-insensitively). `e20a9ce7` merges `feat/browser-engine` (chunk `build-browser-engine`; owner accepted security finding N5 as a tracked follow-up). Browser migrations renumbered to `0056`–`0058` after the wizard's `0053`–`0055`; the browser engine's revision-content rules moved into the wizard's shared `ConnectionContentChecker`; the Runner tool runtime takes both the host policy and the Browser runtime.
- **Merge checks (AgentPlatformMerge):** CredentialHosts 119, CredentialBroker 236, AgentToolkit 452, PlatformApi 46, Artifacts 35 (1 skipped), BrowserEngine 363 live with real Chromium, full AgentRunner 935 of 936 then the one failure (a lab seeder SQL connection timeout under load) passed alone. AgentCatalog 749 of 770, RelationalEngine 697 of 698, WebApiGateway 1162 of 1165 and Console vitest 1877 of 1878 under load; every failed class passed when re-run alone (AgentCatalog 140, RelationalEngine 17, WebApiGateway 16, the vitest file 6): SQL timeouts and deadlocks while other agents used the instance. Console build passes.
- **Follow-ups:** the browser engine adopts `ICredentialHostPolicy` through one adapter over `ISecureTextHostGate` (port match, no wildcards for secure text, a `('Browser', scope)` catalog row) and passes connection id and host to the Broker lease (until then a Browser scope given an allowed-hosts list refuses leases: fail closed); N5 frame-origin race (threat model R8); WB-F07 to WB-F09, QA-B11, QA-B12; the import rate limiter moves to SQL before the Platform API scales out.

## 2026-11-19: Email intake, wizard save path for Mailbox and named tests (merged at `81405543`)
Chunk `build-email-intake`, continuation. No new migration: `0056` (now `0059`) gains a `REVOKE INSERT` so the Runner can insert message artifact grants on a database that ran the draft script.

**Achieved**
- **Mailbox through the wizard:** `POST /api/v1/connections/wizard` with `typeKey: "mailbox"` and `mailbox: { protocol, server, port, security, mailboxAddress }` saves the owned definition (engine `Mailbox`, provider = protocol, icon `mail`, no operations), its Draft version, the Draft revision (base URL `mailbox:details`, no parameters, target type `Mailbox`) and the details row in ONE transaction.
  - The details rules are one set (`MailboxDetailsRules` in EmailIntake.Domain), shared by the wizard and `PUT .../draft/mailbox-details`.
  - `EngineManifestValidator` has a Mailbox branch: fixed header, exact `auth: { type: mailbox }`, a registered provider, and an empty operations array (`OPERATIONS_NOT_ALLOWED`).
  - The details are revision content: in the revision hash the approver signs, and in the approver's diff. Submitting needs the details and a credential scope (`CREDENTIAL_REQUIRED`). The ONE approval is maker-checker as for every connection.
  - `graph` is refused (`PROTOCOL_NOT_AVAILABLE`) until a Runner reports it.
- **The Runner reports the Mailbox engine:** `MailboxConnectorCatalog` adds connector type `Mailbox` with two internal operations that ARE its providers: `imap` Available with `EmailIntake:Enabled`, `graph` only with `EmailIntake:Graph:Enabled` too; otherwise Planned. `SqlRegisteredEngineSource` reads Mailbox's providers from those Available operations, so the wizard card turns available, and back to coming soon when a Runner stops serving it. No tool can pick or run them.
- **Hardening:** mailbox details and mailbox jobs are accepted only for a connection whose definition engine is `Mailbox`; a details save makes the caller the revision's author (a contributor, so maker-checker covers it).

**Tests**
- AgentRunner `MailboxWizardEndToEndTests` [IMAP]: wizard create, author refused, second-person approval, Test and Discover as Runner jobs against GreenMail with a Broker-delivered login, an intake cycle into the real artifact store, the dispatcher's queue item, every lease revoked, the password in no sink. `MailboxConnectorCatalogTests`.
- AgentCatalog `MailboxWizardTests` (card, one-transaction save, refused details, graph, manifest rules, approval and hash). WebApiGateway `ConnectionWizardHttpTests.MailboxWizard_OverHttp`; `ArtifactRoutesHttpTests.ArtifactDownloadTests_IntakeArtifact_AttachmentDispositionNosniff` (EI-C40).
- EmailIntake `IntakeArtifactTests.StoredWithTenantProjectAndHash` (EI-C27, real artifact store), `MailboxTestJobTests.RowCarriesIdsOnly` (EI-C03), `IntakeGrantMigrationTests`; `IntakeSecretSinkTests_MarkerPasswordNowhere` now also scans the queue item, artifact rows and bytes, and `dt.History`/`dt.Payloads` (EI-C12).
- CredentialBroker `BrokerIntakeProbeCapTests` (the probe cap counts intake leases, EI-C42).

**Follow-ups**
- The connection type contract test now follows the catalog for the mailbox card. `AgentTemplatesHttpTests.Use_PlannedTemplate_Is409NamingTheEngines` depends on catalog state (it fails on the wizard branch head too once a Runner has registered Relational in the test database).
- `SqlRegisteredEngineSource` maps no provider for Relational, so on a real stack the SQL Server card stays coming soon (wizard branch).

## 2026-11-19: Email intake, server side (merged at `81405543`)
Chunk `build-email-intake`, built on top of the connection wizard branch. Migration `0056`, renumbered `0059` when master was merged on 2026-11-20.

**Achieved**
- New component `EmailIntake`, with Domain, Application, Infrastructure and a MailKit adapter. The adapter is the only project that references MailKitLite/MimeKitLite 4.18.1.
- The Runner intake worker:
  - takes a SQL lease per intake, then one run-less Broker lease per cycle (purpose `MailboxIntake`);
  - connects over IMAP with TLS only, resolving DNS once, validating every address, and pinning a certificate only for loopback in Development;
  - parses MIME with caps on depth, part count, headers, size and time;
  - applies the attachment allow-list (sniffed type, extension and declared type must agree; XLSX is checked by its central directory only);
  - stores attachments as intake artifacts;
  - claims each message insert-first with a claim token, commits `Stored` with the audit written first, then marks it with a keyword or a move.
- The Platform API dispatcher acts as the `email-intake` account. It delivers each stored message exactly once, as a queue item (Reference `email:<MessageId>`) or as an idempotent run with `IntakeMessageId`.
- Intake routes (project-scoped, same 404), mailbox details, and Test and Discover jobs.
- The artifact owner model (Q1).
- The Mailbox target type and purpose in allowed hosts.
- The Graph client: off by default, tested only against a stub.
- `scripts/email-test-server.ps1`.

**Tests**
- EmailIntake suite, with [IMAP] tests against GreenMail in Docker on 127.0.0.1:6894. They cover:
  - exactly once with two Runners, a kill mid-cycle and lease loss;
  - the allow-list and oversize refusal;
  - the marker password, address, subject and filename appearing in no log or audit record.
- Broker `BrokerIntakeLeaseTests`, AgentRunner `MailboxCredentialSourceTests` and AgentCatalog `MailboxConnectionTypeTests`.
- Counts per suite are in the chunk report.

**Follow-ups**
- ~~Wire the wizard save path for Mailbox~~ (done, see the entry above).
- A queue consumer that writes artifact grants.
- IMAPS for the demo lab (Q2).
- A harness that enforces untrusted fields (Q4).
- A Broker token exchange for Graph (Q7).
- An optional DMARC requirement (Q6).
- The Console screens and the help page (UI Dev).
- The final migration renumber.

## 2026-11-19: Browser engine (merged at `e20a9ce7`, branch `feat/browser-engine`)
Chunk `build-browser-engine`, revision cycle 1 after Security and QA review. Migrations `0056` to `0058` (renumbered at merge).
- **Achieved:** the Browser engine on Playwright for .NET in the Agent Runner: 24 of the 34 catalog operations Available, secure text typed from a Broker lease with the page checked at the moment of typing, per-session egress proxy, evidence (screenshots, trace, downloads, uploads) in the run's artifact scope, Console evidence view, tool editor pin, help page. Engine off by default (`BrowserEngine:Enabled`).
- **Revision 1:** frame origins now come from the browser-reported frame URL (a page overwriting `self.origin` can no longer pass a cross-origin frame); a session is bound to the connection revision (`CONNECTION_CHANGED`, closed with reason `connectionChanged`); the download cap is enforced while the file downloads and a step waits for its downloads; the browser process gets an allow-listed environment; `send_hotkey` refuses clipboard chords; the work-root purge deletes only the engine's own profile folders and refuses a filesystem root; `read_document` refuses traces and screenshots; the close audit names the project; the secure fill is checked to have landed; the host gate is asked before the credential is leased; the trace id is reported as `traceRef`. New tests: Runner dispatch over a fake runtime, the marker sweep over the real runtime, real Chromium and real audit rows, sink and replay controls, a deterministic catalog registration test.
- **Owner decision (2026-11-19):** security finding N5 left open after two revision cycles is accepted as a tracked follow-up (threat model R8); the chunk goes to the owner for merge approval.
- **Follow-ups:**
  - DevOps: the Linux seccomp profile for Chromium, and moving the engine flag out of the Kubernetes base.
  - `build-connection-wizard`: the credential scope's allowed-hosts list replaces the interim start-host gate (`ISecureTextHostGate`).
  - Saved login state; Edge and Firefox; the other 10 operations.
  - Renumber migrations `0053` to `0055` at merge (the last on master is `0052`).
  - Audit event names use dashes (`browser.secure-text.used`); the threat model section 10 still shows underscores.

## 2026-11-19: Connection wizard part B: relational (SQL Server) wiring, S1 to S3 (merged at `a1600ab3`)
Chunk `build-connection-wizard`, deliverable 8 and the relational half of deliverable 4. Migration `0055` (provisional number; part A holds 0053 and 0054).
- **Achieved:** a vault-delivered SQL login (`BrokerDatabaseLoginSource`: one lease per run call, the run-less probe lease of a Test or Discover job, exactly `{ username, password }`, bound server, revoke on dispose, audited before the login is returned) so the Runner composes the Broker source in every environment and the integrated source only in Development with the opt-in; the platform-database guard by server identity (S1), the shared system-object rule (S2) and the query cost guard on by default (S3: operator default 100, per connection Default, Custom or Off as revision content, error 8649 is `DB_QUERY_TOO_EXPENSIVE`; the read-only login runs the SET); relational manifests are saved, imported and published through the legacy routes with the relational validators; the connection-details API (GET and PUT) and the wizard's SQL Server card (coming soon until the engine is registered) with Test and Discover as Runner jobs (ids only, audited) whose ticks generate the owned definition in one transaction; the relational details are part of the revision hash of the one approval (part A deviation 10 closed); `runner.database.login-delivered` and the `relational.*` events go through `IAuditWriter`; follow-ups WA-F10 (explicit test kind mapping), WA-F11 (per-user limit on file import routes) and WA-F12 (audit note) done.
- **Tests:** RelationalEngine 695, named tests in `PartBUnitTests`, `PartBLiveTests`; Broker `BrokerRelationalProbeTests`; AgentCatalog `RelationalWizardTests`, `ImportRateLimitTests`; AgentRunner `BrokerDatabaseLoginSourceTests` and the live `RelationalWizardEndToEndTests` (wizard, real Broker process, Runner jobs, a run reads rows, the password is searched for in audit, leases, logs and DTF payloads: closes R45).
- **Follow-ups:** the Console screens for the SQL Server card and the allowed-hosts list; the final migration renumber; `docs/secrets.md` operator note: a dynamic (HashiCorp) database role must have revocation statements that KILL the login's sessions.

## 2026-11-19: Connection wizard server side: plug-in contract, one transaction save, one approval, sample request, import by URL (merged at `a1600ab3`)
Chunk `build-connection-wizard`, deliverables 1, 2 and 4, server side. Migration `0054` (provisional number).
- **Achieved:** the engine plug-in contract and `GET /api/v1/connection-types` (REST registered; the other eight cards are "coming soon"); the wizard save in one transaction over an owned definition, its Draft version and the Draft revision; one approval per connection (submissions with content hashes, contributors recorded by triggers, second-person approval that publishes the version and activates the revision atomically, SQL backstops, withdraw, a review read model with the generated definition diff and the credential host line); legacy publish and activate refuse owned objects; the sample request (Runner, no redirects, proposal of structure only); import by URL (Runner `SpecImportWorker`, no credential, no redirects, 2 MiB, 15 s); draft tool generation through the Agent Catalog writer; audit for every new action.
- **Tests:** per suite counts in the report of this part; named tests `EngineDescriptorContractTests`, `ConnectionWizardTransactionTests`, `ConnectionApprovalTests`, `SampleRequestTests`, `SampleRequestRunnerTests`, `SpecImportByUrlTests`, `LegacyConnectionCompatibilityTests`.
- **Follow-ups:** the Console screens and help, part B (relational wiring and S1 to S3), generating tools before approval (needs an owner decision), the final migration renumber.

## 2026-11-19: Allowed hosts per credential scope and credentialed Draft tests (merged at `a1600ab3`)
Chunk `build-connection-wizard`, deliverable 7, server side. Migration `0053` (provisional number).
- **Achieved:** new component `CredentialHosts` with `ICredentialHostPolicy` (shared with the browser engine), the host normaliser, the decision table and the Admin list service; migration with bound scopes, Pending and Active entries (second-person approval, 50 per scope), `credentials.hosts.manage` for Admin and new `ConnectionTests` columns; Admin routes and the credential picker; Broker host binding for probe and run leases (run leases carry `ConnectionId`); Runner decisions before any lease and for every page, a connect-time assertion, and a Draft credentialed test that refuses every redirect, is GET or HEAD only, and stores a type-skeleton preview and the credential mode. Every request, refusal, lease and delivery is audited.
- **Existing tests updated, intent kept:** `BrokerProbeServiceTests.NonActiveRevision_IsDenied_AndNothingIsIssued` became `DraftWithoutListedHost_IsDenied`; the host-level Draft case moved to `BrokerProbeHostBindingTests`; `ConnectionTestCredentialTests.DraftRevision_IsProbedWithoutACredential` stays as the unbound-scope case.
- **Follow-ups:** part A2 (wizard service, one approval, sample request, import by URL, engine plug-in contract), part B (relational wiring, S1 to S3), the Console screens and help, and the final migration renumber.

## 2026-11-19: Starter agent templates, phase 1 (merged)
`8504d6ce` merges `feat/starter-agents` (chunk `build-starter-agents`, phase 1, ADR 0002). No migration, no tables.
- **Achieved:** six embedded, versioned JSON agent templates; four Available (`document-extractor` with the `read_document` tool and the Documents engine, `validator` with the lab's nine reason codes, `classifier-router`, `summarizer-reporter`) and two Planned (`data-fetcher`: Relational and Files engines; `web-navigator`: Browser engine). Status is derived from the registered engines, and a template with no instructions or schemas is Planned. Endpoints `GET /api/v1/agent-templates`, `GET /api/v1/agent-templates/{id}` (agents.view) and `POST /api/v1/agent-templates/{id}/use` (agents.manage; tools.manage to create the tool; 201, 400, 403, 404, 409). Use copies the template as a Draft only, never publishes, keeps maker-checker, reuses an existing tenant tool instead of duplicating, and records provenance in the agent description. Console: Agent Hub Templates tab (`/agent-hub?tab=templates`), a use dialog and five help pages.
- **Tests:** AgentCatalog 573, WebApiGateway 1041, PlatformApi 46, plus 2 AgentRunner PDF tests. AgentRunner full suite 726 (725 passed on the first run; the one failure, ApChain_MissingMappedPath, was a SQL execution timeout under load and passes on rerun, 4 of 4 in its class), AgentContracts 161, AgentHarness 72, Console tsc and build clean, full vitest 1657 of 1657. Live start on side ports (API 8800, Broker 8844, Console 5190) against AgentPlatformStarters: the list shows six templates, four Available and two Planned, a validator copy returned 201 as a Draft, and a Planned template returned 409.
- **Security:** threat note `docs/architecture/threat-models/starter-agents.md`; sign-off pending a re-check of the S1 and S2 fixes (fixed).
- **Follow-ups:**
  - S4: `maxLength` and `maxItems` bounds on the extractor and validator schemas (needs the ApContract fixtures and lab expectations changed too).
  - S6: the support-triage workflow must send unknown classifier categories to review.
  - S7: a provenance column, if anything ever trusts provenance.
  - Example workflows (deliverable 3); generate tools and the template wizard (2a, 2b) wait for the engines and `build-connector-credentials`.
  - Data Fetcher and Web Navigator when their engines land (check the engine ids).
  - `UseTemplateDialog.tsx`: the line that strips the old " Nothing was created." phrase is now partly dead.
  - Audit actions for `build-platform-audit`: `agent.template.use` (tenant, user, template id and version, agent id, draft version id, project id), `agent.template.use.refused` (template id, missing engines or unreachable project), `tool.created` and `tool.reused` as side effects, `agent.draft.created`.

## 2026-11-19: Relational engine, SQL Server (merged)
`25ec83f2` merges `feat/data-relational` (chunk `build-data-engine-relational`, Data Dev (relational); revision cycle 1 after QA). Migration `0052` (renumbered from the provisional `0049` at merge).
- **Achieved:** a read-only SQL Server engine (`Relational`): approved queries with bound parameters, read-table, describe schema, introspection proposals for review, write-right warning on test connection, 1,000-record cap with `truncated`, artifact-store spill, sensitive-column redaction, fixed error codes, usage records as log events, Runner dispatch, and a help page. Demo-lab proof against a throwaway ERP database (dropped afterwards).
- **Revision 1 (QA):** the validator accepted system catalogs written as `[sys ].objects` or with fullwidth letters; delimited identifiers must now be ASCII with no padding and COLLATE takes a collation-shaped word only (R4 variants plus a live proof that none reaches the server). Added recorder and Activity-capture tests, the `Sensitive` flag on parameter declarations, and `AGENTPLATFORM_REQUIRE_LIVE=1`.
- **Tests:** RelationalEngine 656, AgentToolkit 313, AgentCatalog 446; Console help tests 15.
- **Merge checks (after merging credentials in):** RelationalEngine 656, AgentToolkit 341, AgentCatalog 472, full AgentRunner 754; the definition runtime now takes both the secret-delivery audit and the Relational runtime.
- **Follow-ups (moved into `build-connection-wizard`):** connection wizard and Platform API save/publish path for Relational manifests; connection-details authoring API; R45 with `build-connector-credentials`; real OpenTelemetry exporter test (R46); R48 step-details masker; R22 cost guard; verify the TCP/TLS live path.

## 2026-11-19: Connector credentials, shared audit (merged)
Merged 2026-11-19 at `03c9da80` from branch `feat/connector-credentials` (chunk `build-connector-credentials`, Tier 10; Security Architect (credentials), Backend Dev (credentials), UI Dev, Security Engineer, QA Engineer; 1 revision cycle). Migrations `0049_Security_CredentialLeases.sql`, `0050_Audit_PlatformAudit.sql`, `0051_Security_ProbeLeases.sql` (last is 0051). Not merged and not pushed; the owner approves the merge.
- **Achieved:** connectors now authenticate for real. The Credential Broker authenticates every caller (signed Runner assertion, Broker audience, `svc.credentials.lease`, `.revoke`, `.probe`; user tokens refused), scopes are tenant-bound (E1: role `t<tenant 32 hex>_<target>_<scope>`, static name `credentials/<tenant>/<target>/<scope>`), every issued credential is recorded in `security.CredentialLeases` before it is returned and a reaper revokes expired ones, the Runner leases the secret at call time and the HttpApi engine places it (header, query, basic, bearer; `database-login` refused) and scrubs it from output (E2), a fixed parameter on the credential's name is refused (N1), and a credentialed Test connection uses a run-less probe lease for Active revisions. A shared append-only, hash-chained audit store (`audit.AuditEvents`) records caller, called machine, IP, identity and outcome on these paths, with the Admin read API `GET /api/v1/audit/events` (`audit.read`).
- **Four commit groups:** (1) `75db696b` Broker authentication, tenant-bound leases, lease table and reaper; (2) `c909a0f1` the shared Audit component; (3) `8179d80f` Runner secret delivery on the HttpApi engine and `c9f46221` the probe lease for Test connection; (4) revision 1 and docs: `5abffbd0` (TLS guards, Draft probe refused, coalescer and flood controls, reaper back-off, one scope-name rule), `841c0b80` and `65466895` (threat model, audit docs), `959b73e3`, `4583c66a` (Console wording and scope rules) and the status, secrets, ADR and test-guide documentation. Merge of master (agent contracts) `799c5c09` renumbered the migrations.
- **Security review:** threat model `docs/architecture/threat-model-connector-credentials.md`. Blocking findings CC-F01 (no TLS guard) and CC-F02 (Draft revision probe) and CC-F03 to CC-F05, CC-F09 to CC-F12 closed in revision 1. ADR 0003 E1 and VS-11 closed (except the vault role TTL check).
- **Tests (final verification, database AgentPlatformCreds):** CredentialBroker 196, Audit 73, full AgentRunner 752 of 753 (the one failure, `OpenTelemetryRunTraceTests.OneRun_IsOneTrace_AcrossPlatformApiRunStartAndRunner`, was a SQL execution timeout while dropping a test DTF schema in cleanup; the class passes alone, 3 of 3). Live start from the worktree on side ports (Platform API 8800, Broker 8844, Console 5190): anonymous and user-token calls refused with 401, a Runner-key-signed lease granted and revoked, lease and audit rows written.
- **Follow-ups:** `build-platform-audit` to move the other components onto the audit store; a relational engine for the `database-login` placement; an audit viewer screen in the Console; Broker TLS or mutual TLS deployment (the code enforces only the address guards); a bounded `jti` replay cache (CC-F14); deferred findings CC-F06 (static vaults are standing secrets), CC-F07, CC-F08, CC-F13 (per-host database logins) and CC-F15 to CC-F18.

## 2026-11-18: Agent contracts (merged)
`1ff1d8ac` merges `feat/agent-contracts` (chunk `build-agent-contracts`, ADR 0002; Backend Architect (contracts), Data Dev, Backend Dev, UI Dev, Security Engineer, QA Engineer; 1 revision cycle). Migration `0048_Agents_ContractSchemas.sql` (built as 0049 and renumbered at merge). Owner decision (S8): publishing a schema-only change keeps one-person publish (versions are pinned, the promotion check catches mismatched bindings, and platform audit will record schema changes). Tests: full AgentRunner 724, AgentContracts 161, AgentCatalog 446, AgentHarness 72, WorkflowRegistry 288, LlmGateway 222, WebApiGateway 1,024, Console 1,647.
- **Achieved:** input and output JSON Schema on agent versions (validated at save and publish, immutable on publish); the result envelope; `submit_result` with one repair attempt; typed input through `InputBindings`; the `data.transform` Map Data node (node types 13 to 15 in the descriptor catalog); the `AGENT_INPUT_MISMATCH` promotion gate with a `field`; Studio typed pickers and warnings; Agent Hub schema editors and version diff; BCL-only validator in `src/AgentContracts/AgentPlatform.AgentContracts.Domain`.
- **Security review:** threat note `docs/architecture/threat-models/agent-contracts.md`, findings S1 to S9. S1 (no validator work budget) and S2 (`$` accepting a trailing newline) were blocking and fixed in revision 1, with S3 (control characters in error paths), S4 (prototype-safe editors), S5 (authored `*Resolved` properties), S6 (fail-closed artifact check), S7 (transform schema secret scan) and S9 (reserved `submit_result` name). S8 (a schema-only change needs no second person to publish) is open as an owner policy question.
- **Tests (as reported):** AgentContracts 161, AgentCatalog 446, AgentHarness 72, WorkflowRegistry 288, WebApiGateway 1024, LlmGateway 222, AgentRunner 724 (full suite), Console vitest 174 files and 1645 tests (reported before revision 1). Test hardening after QA review added exact assertions for the duplicate-key result and the hostile-schema probes.
- **Follow-ups:** `build-platform-audit` actions (threat note section 6); `build-starter-agents` binding to the AP fixtures in `tests/Shared/ApContract/`; owner decision on S8; a sub-workflow allow-list for `data.transform`; a possible warning when `MaxToolCallsPerNode` is 1 with an output schema.


## 2026-11-18: AP demo lab, phase 2a
`00386806` merges `feat/ap-demo-lab-2a` (chunk `build-ap-demo-lab`, still open; Backend Architect (aplab2), Backend Dev, DevOps Dev, Security Engineer; no revision cycles; two owner fixes by the PO: one reason code `QTY_EXCEEDS_RECEIVED`, and a table-only grant for the payments writer). Lab files only; no migration.
- **Cases:** 13 case types with expected outcomes; multi-page invoices continue the line table on page 2; a scanned invoice has no text layer and reads as `NEEDS_OCR`.
- **Sinks and scoring:** `ap.ApprovedPayments` with an insert-only writer login, a notifications mailbox, and a scorer reporting routing and extraction accuracy, touchless rate and override rate from a documented outcome file.
- **Checks:** 81 lab tests; PO ran the PDF reader on generated multi-page, credit-note, partial-delivery and scanned invoices (line tables found on all text invoices; the scanned one is `NEEDS_OCR`) and checked a multi-page invoice visually.

## 2026-11-18: PDF document reading
`bb3d7c58` merges `feat/pdf-reading` (chunk `build-pdf-document-reading`; Backend Architect (pdf), Backend Dev, Security Engineer, QA Engineer; 2 revision cycles: a sandboxed worker process after hostile PDFs crashed the Runner, then line-table detection after owner testing found it on only 3 of 20 lab invoices). Master (vault-backed secrets) was merged into the branch first; the solution and Runner project conflicts kept both sides. No migration.
- **`read_document`:** text and tables per page from PDFs in the artifact store, from the Run tool step or agents; scans return `NEEDS_OCR`; output marked untrusted.
- **Safety:** PdfPig behind one adapter, parsing in a separate worker process with size, page, time and memory caps; seven hostile PDF cases leave the Runner running.
- **Tests:** full AgentRunner 686 on the merged code, catalog documents 12, Secrets 209; owner-run validator on 20 lab invoices: line table found on 20 of 20.

## 2026-11-18: AP demo lab, phase 1
`951687ff` merges `feat/ap-demo-lab` phase 1 (chunk `build-ap-demo-lab`, still open for phase 2; Backend Architect (aplab), DevOps Dev, Backend Dev, Security Engineer, QA Engineer; 2 revision cycles: a flaky smoke script, then invoice text in reading order).
- **Lab:** ERP database and read-only ERP API, supplier portal, smtp4dev mail server, invoice generator with an answer-key manifest, and start, stop, reset, smoke, send and drop scripts. New files only; nothing in `src/`, `tests/` or the main solution.
- **Invoice PDFs** come from a small hand-written PDF writer (no PDF library); text is emitted in reading order and checked with PdfPig. The PO checked one sample of each layout visually.
- **Tests:** 43 lab tests; end-to-end run of up, smoke, 20 invoices over IMAP, portal drop, reset and down. Security fixed a seeder database guard, portal stack traces and a command-line connection string.

## 2026-11-18: Vault-backed secrets
`19484d52` merges `feat/vault-secrets` (chunk `build-vault-secrets`; Security Architect (vault), Backend Dev, DevOps Dev, Security Engineer, QA Engineer; 3 revision cycles, the third an owner-approved exception for rotation rules B1). No migration (last is still 0047), no tables; one Admin endpoint, `GET /api/v1/admin/secret-health`.
- **One port for every platform secret:** `IPlatformSecretProvider` with four adapters (HashiCorp Vault KV v2, Azure Key Vault, CyberArk Conjur REST, Development user secrets) in `src/Secrets`. Switching vault is configuration only (`Secrets:Provider`). Design in ADR 0003; operator guide `docs/secrets.md`; threat model `docs/architecture/threat-model-vault-secrets.md`.
- **Consumers moved behind it:** artifact key ring and S3 keys, LLM provider key ring, Runner service private key and Platform API public key, user token signing key, OTLP headers, per-host connection strings, and the Credential Broker's credentials (HashiCorp dynamic leases; Azure and Conjur as stored credentials).
- **Production refuses config-borne secrets:** outside Development a provider is required and the host will not start if a secret arrives through configuration or the environment (`ProductionSecretGuard`). Key rings rotate in place without a restart.
- **Security review:** findings VS-01 to VS-06, VS-09, VS-14 and VS-16 closed (Broker revoke hardened to the Broker's own lease path, Conjur rotation labels, no redirect following, guard widening, OTLP overlay order, Azure authority https, response cap, redacted names). A one-identity-per-host vault policy is documented (VS-02).
- **Dev support:** optional dev vault container, seed scripts and a `-Vault` switch on `dev-services-up`.
- **Revision 2 (owner decisions, same day):** VS-08 closed: a refreshed key set that drops a key still needed, activates a key without a higher `generation`, or changes a key's material is refused (the last good set stays, a value-free warning is logged, status `RefusedRefresh`). New `ISecretHealth` and the Admin-only `GET /api/v1/admin/secret-health` (`{ items: [{ name, state, reason }] }`, names and fixed strings only; `RotationNeeded` for a single key or a key older than `Secrets:Rotation:MaxAgeDays`). VS-15 closed: two keys (primary and secondary) for the artifact and LLM rings, the user-token key and the Runner key pair, with the three-step rotation procedure in `docs/secrets.md`; the Platform API accepts both Runner public keys and both user-token keys and follows the vault without a restart (`PlatformKeySetRefresher`); the Runner signs with the active private key. Key-set wire format gained optional `generation`, `rotatedAt`, `retired`, `createdAt` (ADR 0003 section 8). `scripts/dev-vault-seed.ps1` and `.sh` now write two keys per ring and two Runner key pairs, plus the user-token ring. E1 moved to `build-connector-credentials`.
- **Revision 3 (owner-approved exception):** VS-08 hardened and closed. A refreshed key set is also refused when its new active id was not already listed (`UnlistedActivation`), the active id is retired (`ActiveKeyRetired`), a retired id returns (`RetiredKeyReturned`) or the generation jumps by more than 1000 or sits near `int.MaxValue` (`GenerationOutOfRange`). The provider no longer accepts a set its consumer cannot load (the Runner issuer and the Platform API register a check; the issuer also keeps its last good key), and `RefusedRefresh` clears when the vault returns to the accepted version or a valid newer one is accepted. `scripts/dev-vault-seed.sh` sends the secret through stdin instead of the curl command line. Residual: secret-health is visible to every tenant's Admin until a platform-operator permission exists.
- **Follow-ups:** deferred VS-10 (deployment pins the environment name), VS-11 (Broker lease role naming and TTL, with `build-connector-credentials`), VS-12 (fail-open defaults), VS-13 (HashiCorp re-login amplification). Azure and Conjur adapters are tested only against fakes; try them against a real vault before relying on them. The Broker in production needs `Secrets:Broker:<provider>:PathPrefix`; the LLM key ring is mandatory when a provider is configured.
- **Escalation E1 (spec level, for the owner):** the Credential Broker's routes authenticate no caller and keep no lease table, and `/credentials/revoke` trusts the lease in the request body. The chunk only mitigates it (revoke accepts only a lease id under the Broker's own role path). Proposed fix: service-token authentication on Broker routes with a `svc.*` permission, and a persisted lease record so revoke looks up `BackendLeaseId` by the Broker's own `LeaseId` and checks the run. Owner decision: planned in `build-connector-credentials`, not in this branch.

## 2026-11-18: Repository restructure
`83895cdf` merges `chore/repo-restructure` (chunk `build-repo-restructure`; Backend Architect (restructure), DevOps Dev, UI Dev, QA Engineer; no revision cycles). No behaviour change, no migration.
- **Backend:** 69 projects moved with `git mv` into 21 component folders, `src/<Component>/AgentPlatform.<Component>.<Layer>/`; names and namespaces unchanged; tests flat; the solution has component folders.
- **Console:** `src/app`, `src/features/*`, `src/shared/*`, with the `@/` alias.
- `dev-services-up` gains optional `-ConsolePort` and `-ConnectionString`; `.gitignore` exceptions keep `src/Artifacts/` and `src/features/release/` tracked; the node type list test now expects 14 types (`tool.run`), which had left master red.
- **Tests:** every backend suite green (AgentRunner 565, Gateway 1,017), Console 1,532. After merging, stop services, clean build, restart.

## 2026-11-18: Pagination
`158478c2` merges `feat/pagination` (chunk `build-console-pagination`, lean; Frontend Architect (paging), built by UI Dev (paging); 1 revision cycle, which made server paging real; owner tested on side ports).
- **One hand-built Pager** on every grid (no new library); **query-level paging** on approvals, users, assets, project members, agents and tools, with filters applied before the count; the grids request one server page at a time.
- **Tests:** Console 1,480, Gateway 1,017, Approvals 91, Agent Runner 517; per-route tests with 150 rows. No migration.

## 2026-11-18: Run tool step
`cc6d847c` merges `feat/run-tool-step` (chunk `build-run-tool-step`, lean; Backend Architect (runtool), built by Backend Dev and UI Dev (runtool), Security Engineer threat note; 1 revision cycle; owner tested on side ports).
- **A "Run tool" step** (`tool.run`) in Studio runs a published tool directly with no model, through the same governed path as agent tool calls (owner option A), so mechanical work no longer needs an agent.
- **Review fixes:** a legacy HttpApi write tool is never auto-retried; promotion refuses mismatched or missing tool pins; fixed-parameter name tricks tested.
- **Tests:** Agent Runner 565, Registry 251, Console 1,510. No migration.
- **Process:** branch testing now uses one persistent database, `AgentPlatformOwnerTest` (owner, 2026-11-18), so test setup carries over between branches.

## 2026-11-18: Connector framework
`36206dfd` merges `feat/connector-framework` (chunk `build-connector-framework`; Backend Architect on Opus, built by Data Dev, Backend Dev and UI Dev (cfw), Security Architect full threat model and sign-off, Security Engineer and QA Engineer (cfw); 2 revision cycles; owner tested on side ports).
- **Connectors as data** (ADR 0001): tenant-level definitions with versions and maker-checker publish; connections with second-person activation; OpenAPI, Postman and manifest import; definition-backed tools with fixed parameters; the HTTP definition engine with server-side request forgery guards.
- **Results and artifacts:** a 1,000-record cap with model summaries; an encrypted artifact store (Local and S3) with quotas, retention purge and audited downloads; `read_artifact`; Test connection from the Runner.
- **Owner fixes while testing:** internal operations (the engine's `definition` entry) are never listed or directly pickable (migration 0047).
- **Owner decisions:** E1 and E2 (credentials) after vault-backed secrets; E3 every platform secret from the approved vault through one seam (`build-vault-secrets`); E4 and E6 accepted; E5 runs never deleted, only purged by retention. Follow-ups queued: Run tool step, connection wizard, vault-backed secrets, connector credentials.
- **Tests:** Agent Runner 517, Gateway 1,008, Agent Catalog 404, Registry 250, Agent Toolkit 312, Platform API 44, Artifacts 27, Console 1,458.
- **Apply:** `--seed` (0045, 0047), then restart. Artifacts stay off until `Artifacts:*` is configured.

## 2026-11-18: Workflow names unique per project
`4abd9823` merges `feat/workflow-names` (chunk `build-workflow-names-per-project`; Backend Architect (wfnames), built by Data Dev, Backend Dev and UI Dev (wfnames), reviewed by Security Engineer (threat note) and QA Engineer (wfnames); 1 revision cycle; owner tested on side ports).
- **Workflow names are unique inside a project** (migration 0046), not across the tenant, which removes the cross-project name oracle. No code resolves a workflow by name.
- **Project shown beside workflow names** in cross-project views, with `projectName` on the workflow, release, approval and agent-usage responses (access-checked).
- **Also fixed:** the AgentRunner replay tests (crash recovery around approvals) failed on master since membership hardening, because their test host never wired the new approval project-access check (`530bab07`, test-only; product behaviour was correct). New merge rule in CLAUDE.md: changes to approvals, permissions, membership, tokens, orchestration or the Runner must run the full AgentRunner suite.
- **Tests:** Agent Runner 463, Registry 240, Gateway 916, Platform API 44, Console 1,330.
- **Apply:** `--seed` (0046), then restart.
- **Follow-ups:** batch project-name lookup; redact duplicate-key text in EF error logs; `OpenTelemetryRunTraceTests.PublicRunStart_WithForeignTraceparent...` failed twice in full runs and passed alone (watch); the Runner test fixture should take a free port instead of 8843.

## 2026-11-17: Console navigation consolidation and Studio right dock
`613ac8a1` merges `feat/nav-consolidation` (chunk `build-console-nav-consolidation`; Frontend Architect, built by UI Dev (nav), reviewed by QA Engineer (nav); approved with no revision cycle; owner tested on the branch Console).
- **Navigation:** Queues and Assets left the left nav. Queues are a tab of Runs; project assets are under Projects, with a Shared entry for tenant-wide assets and queues; old links redirect with the scope kept.
- **Studio right dock:** Properties and Assistant share one full-height dock (tabs, optional split, resize, collapse, remembered layout, drawer on narrow screens); no floating windows (owner).
- **Tests:** Console 1,318 (150 files); build passes. Playwright spec `e2e/nav-consolidation.spec.ts` added, not run (needs the real stack).
- **Follow-ups:** a nav route to Queues for users without `runs.view` (owner: keep as is for now); dock drawer focus trap; pointer events for touch resize; a viewport-relative maximum dock width.

## 2026-11-15: Membership hardening
`0e2b03a6` merges `feat/membership-hardening` (chunk `build-membership-hardening`; Backend Architect, built by Data Dev (memb) and Backend Dev (memb), reviewed by Security Engineer (memb) with a threat note and QA Engineer (memb); 1 revision cycle; owner tested the last-owner guard on side ports).
- **Last-owner guard:** removing or demoting the last Project Owner is refused (409 `last_project_owner`), race-safe, for Admins too.
- **No parameter ceiling:** membership-filtered lists work for users in thousands of projects (tested with 2,300); the usage report's 1,000-project cap is gone.
- **Approval notifications** go only to members of the run's project and tenant Admins; the Approvals Admin check is `personas.manage`.
- **Chat sessions** take their project from the workflow; **member lists** show names without email; **name clashes** return one generic "not available".
- **Also:** the migration tool now refuses unknown arguments and prints usage for `--help` (`6f531cfb`), after an agent's `--help` run migrated `AgentPlatformDev` (harmless: it applied the already-approved 0043).
- **Tests:** Gateway 905 (two `RunStatusRepairIntegrationTests` failed under load in the full run and passed alone), Projects 67, Approvals 88, Registry 221, Console 1,165. No migration.
- **Follow-ups:** workflow names unique per project (owner: yes, queued); SLA escalations don't notify the Admins they record (`build-approval-routing`); align 409 body shapes; show ownerless or ghost-owned projects to Admins; chat session project after a workflow moves; `RunStatusRepairIntegrationTests` flakes under load.

## 2026-11-15: Connector operations catalog and node type reference
`5bc8b596` merges `feat/connector-ops` (chunk `build-connector-operations-catalog`; Frontend Architect, built by Data Dev, Backend Dev (conn) and UI Dev, reviewed by Security Engineer (conn) with a threat note and QA Engineer (conn); 2 revision cycles, plus owner-requested changes found while testing).
- **Connector operations as data** (migration 0044): each operation has a category, schemas, side effect, risk and an honest Available or Planned status. Browser Automation (34) and Slack (2) are Planned; Mainframe dropped; HttpApi registers itself at Runner start from a manifest, so a new operation on an existing engine needs no code (ADR 0001 foundation).
- **Planned operations can't be used anywhere:** refused at tool and agent save and publish, promotion and run; the Toolkit Action node now picks connector, then operation, then fields.
- **Node types** come from one server catalog that Studio matches exactly; the Studio palette and Agent Hub show the same reference.
- **Owner changes while testing:** operations and node types as tables with category chips and a Schema or Details button; side effect hidden behind a plain "Changes data" note for writing operations and tools; Browser read-only operations reclassified as Read; Studio aligned to the server (control category, palette group, defaults, agent.invoke retry fields).
- **Also fixed:** the Runner's toolkit fell back to the `AgentPlatformDev` connection string; it now uses its own.
- **Tests:** Agent Runner 462, Gateway 884, Agent Catalog 243, Registry 218, Agent Toolkit 151, Console 1,267.
- **Apply:** `--seed` (0044), then restart.
- **Follow-ups:** a dedicated Runner database role; Tier 12 preconditions (retire undeclared Builtin operations, enforce secure text at run time, review the risk of `get_browser_data`); promotion panel codes; stale properties after an operation switch; add the side effect to the tools list response.

## 2026-11-15: OpenTelemetry and provider-key hardening
`348a2117` merges `feat/opentelemetry` (chunk `build-opentelemetry`; Backend Architect, built by Observability Dev, Backend Dev (otel) and UI Dev, reviewed by Security Architect with a full threat model, Security Engineer (otel) and QA Engineer (otel); 3 revision cycles, after which the owner capped revisions at 2).
- **OpenTelemetry in all three hosts** behind one replaceable adapter (owner: vendor-neutral, Arize-ready); OTLP, File or Null by configuration; nothing exported without an endpoint. One run is one trace; GenAI and OpenInference LLM spans with tenant, project, user and cost; bounded metrics; trace ids in NLog lines. Prompts, secrets, SQL text and URL queries are never exported by default.
- **Provider keys:** rolling key-encryption-key rotation with a CLI; Vault orphan and delete-path fixes; a missing or undecryptable key fails closed (it used to fall back to the tenant default); composite tenant and project foreign keys (migration 0043); "require project keys" also blocks a key-free provider placed first; fixed Console copy for a refused key change.
- **Also:** the intermittent Agent Runner hard-kill replay test is fixed (a test disposed a key in the shared signature cache; another killed the worker before the activity committed); the Aspire dev dashboard compose service uses `0.0.0.0` addresses.
- **Tests:** Agent Runner 390, Gateway 856, LLM Gateway 218, Platform API 42, Credential Broker 31, Observability.OpenTelemetry 110 (new), Console 1,162.
- **Apply:** `--seed` (0043), then restart. No OTLP endpoint is set by default.
- **Follow-ups:** export logs over OTLP (owner: not now); traceparent host allow-list in deployed configuration; trace edge on the Credential Broker; rate limit for promoted error spans; spec §9 and §13 trace-context rules; rotation audit actor once a platform-admin role exists.

## 2026-11-14: Agent Hub
`87b0971` merges `feat/agent-hub` (chunk `build-library-console`; Frontend Architect, built by UI Dev and Backend Dev (hub), reviewed by Security Architect, Security Engineer (hub) and QA Engineer (hub)).
- **Agent Hub** in the Console (Build > Agent Hub): Agents, Tools, Connectors and Node types tabs; agent and tool editors with versions, diff and publish; where used for agents and tools; Studio newer-version notice; help page.
- **Owner decisions applied:** tool archive and unarchive are Admin only (`tools.archive`, migration 0042); tool publish unchanged; an exhausted agent loop is not retried.
- **Also:** every tool call the model makes now counts toward the per-response and per-node caps. Security review fixed where-used pin matching, the row cap applied before project filtering, hostile graphs causing a 500, and project names shown to non-members.
- **Tests:** Gateway 856, Agent Catalog 187, Agent Harness 59, Agent Runner 364 of 365 (the known intermittent hard-kill replay test, which passes alone), Console 1,157.
- **Apply:** `--seed` (0042), then restart.
- **Follow-ups:** `build-connector-operations-catalog` (operation-level connector capabilities, a node type reference in Studio); a run-wide tool-call limit (spec gap); a durable audit row for archive; investigate the intermittent hard-kill replay tests (fixed port 18903); spec §8 and §21 wording for caps, `tools.archive` and the usage routes.

## 2026-11-14: Platform API consolidation (three trust zones)
`185f650` squash-merges `feat/platform-api` (head `4213966`; squashed because an early branch commit held a dev private key, removed before review and trusted by nothing). Chunk `build-platform-api-consolidation`.
- **Three executables instead of seven:** Platform API on :5000 (Gateway, Registry and Approvals routes, trigger scheduler and SLA escalations under SQL leases), Agent Runner Worker, Credential Broker. The old WebApiGateway.Api, WorkflowRegistry.Api/Worker and ApprovalsHitl.Api/Worker hosts are removed. Memory: 243.7 MB working set for 3 processes, against 466.7 MB for 7.
- **User and service principals:** service accounts and `svc.*` permission sets in the database (migration 0040); `app_role` denied writes on those tables (0041). RS256 Runner service tokens; the Platform API holds only the public key and refuses unsafe key configuration at startup. Service routes under `/internal/v1`. A run start with no validated user is refused (403).
- **Deployment:** Dockerfiles, docker-compose, `infra/k8s` and a Terraform network policy for three zones; `docs/network-isolation-design.md` rewritten; diagram updated.
- **Tests:** Gateway 832, PlatformApi 27, Registry 206, Approvals 79, Runner 361 (one known flaky test passes alone), Identity Access 43, Console 1,064; all other suites green.
- **Apply:** `--seed` (0040, 0041), then restart with `scripts/dev-services-up.ps1` (the Runner generates the dev key pair on first start). The Platform API has its own user secrets (`agentplatform-platform-api`).
- **Follow-ups:** five view permissions; per-host SQL logins before any non-dev deployment; a token lifetime cap on the Platform API side and in-process-only accounts unusable from tokens; an internal listener port and CORS exclusion for `/internal/v1`; dev switch-tenant to require a user principal; egress policy, k8s overlays and an isolation-script run; `.gitattributes` for `*.sh`; quieter EF conflict logging; persistent service-action audit; forwarded headers. Spec §18 and §20 need an amendment for three hosts and service permission sets.
- **Also fixed:** `docs/platform-status.md` had its first ~150 lines duplicated into the tool-calling section by the `7b4754c` docs edit; removed.

## 2026-11-13: Agent tool calling and project membership
`a1894c8` merges `feat/agent-tool-calling`; `55284b5` merges `feat/admin-users` through `integ/tools-admin`, whose fix `90bb212` moves the new tenant-settings check in `AgentsController` onto `IProjectAccessPolicy` (the two branches compiled alone but not together). Combined checks: solution build clean; Gateway 788, Agent Catalog 181, Workflow Registry 207, Projects 53, Agent Runner 356, Console 1,063.
- **Tool calling** (`build-agent-tool-calling`, Architect-Tools on Opus, 2 revision cycles; built by Sif, Peggy Carter and Jessica Jones; security by Sentinel-Tools, QA by Captain Britain): real-model tool calls for Anthropic and OpenAI with per-project keys, separate message roles (spec §8, §9, §21 amended), refused malformed and unknown calls, per-version caps under a tenant maximum (migration 0038), tool archive, provider-safe tool names.
- **Admin users and project membership** (`build-admin-users`, Architect Leonora on Opus, 1 revision cycle; built by Laura Kinney, Jessica Drew and Kate Bishop; security by Sentinel-Admin, whose review found the Approvals API could be called directly by a non-member, fixed and re-reviewed): one `IProjectAccessPolicy` across Gateway, Registry and Approvals; membership backfill (migration 0039); user directory, persona holders, project restore, `LastAdmin`; Console Users page, Members tab, archived projects. Spec §15 and §23 amended.
- **Apply:** `--seed` (0038, 0039, DevSeed 0005), then restart.
- **Owner decisions (2026-11-13):** tool archive limited to Admin and Project Owner with an unarchive, the Studio settings read gated for non-admins, and refused calls counted toward caps go into `build-library-console`; agents and tools follow membership with opt-in sharing (`build-agent-sharing`); resources with no project stay open; the last-owner guard, the parameter ceiling and notifications to non-members go into `build-membership-hardening`.

## 2026-11-12: LLM provider settings
`6c77e95` merges `feat/llm-provider-settings`. Chunk `build-llm-provider-settings`: Architect-LlmKeys (Opus), 1 revision cycle, built by Sharon Carter (data), Dum Dum Dugan (backend) and Yelena Belova (Console), security review by Sentinel-LlmKeys (approved; nine hardening fixes re-reviewed).
- Spec §9 completed: the LLM Gateway routing table moved from appsettings into `llm.*` tables, so an Admin switches the model behind an alias in one edit.
- Provider API keys per project with an optional tenant default and a "require project keys" setting; write-only; Vault or the AES-256-GCM dev store; applied per request.
- Usage recorded per project, user and key reference; usage API and project Usage tab; runs record who started them.
- Tests: LLM Gateway 131, Gateway 724, Agent Runner 326, Projects 49, Identity Access 30, Observability 31, Console 1,018; all pass.
- **Apply:** `--seed` (0037 and DevSeed 0004), then set a key-encryption key on both hosts and a tenant default Anthropic key on Configure > Models (see docs/local-development.md). Until then, routes on Anthropic return `ProviderKeyMissing`; the `default` route stays on the fake provider.
- **Owner decisions:** the platform-wide key is retired; project access must follow per-user project membership (added to `build-admin-users`); the reviewers' follow-ups (PowerShell 5.1 key command, now fixed here; orphaned Vault secrets; Vault header-logging test; key-encryption key rotation; project-in-tenant foreign keys; require-project-keys with fake-first chains) go into `build-opentelemetry`.

## 2026-11-12: Console module tests
`c4ae379` merges `feat/console-module-tests`. Chunk `build-console-module-tests`: Architect-MTests, approved first time, built by Darkhawk (Console) and Warlock (backend tests), QA review by Reviewer-QA-MTests. The Architect also re-reviewed `build-console-orchestrator-modules` and approved it (all 19 gaps mapped to the chunks that closed them).
- Reliable Console suite: the TestRunDialog focus assertion now waits for the focus effect; vitest uses a 30s test and hook timeout, a 10s Testing Library async timeout and 4 workers by default (`VITEST_MAX_WORKERS` overrides; owner: keep 4 locally, CI may use more). Five consecutive full runs passed on a quiet machine (112 files, 970 tests).
- Added fakes for the five module clients, HTTP client tests (Queue, Persona, Dashboard, ProjectMembers), Projects, Queues and Personas page tests, an Assets credential-safety test, and real-database tests for `EfAssetManagementReader` (4) and `EfWorkQueueManagementService` (6). No product behaviour changed.
- Follow-up (owner: fold into the next Console chunk): create-403 tests for Projects and Queues, and a queue-create test through the real `IProjectReader`.

## 2026-11-12: Agent invoke
`d455d78` merges `feat/agent-invoke`. Chunk `build-agent-invoke`: Architect-Invoke (Opus), 1 revision cycle (10 items), built by Clea (backend) and Tempest (Studio), security review by Sage and QA review by Jocasta, both re-reviewed the revision.
- Workflows run a pinned, Published agent version with real tool calling through the Harness; the allow-list is enforced twice, and connector, operation and credential scope come only from the pinned ToolVersion. Model alias, iteration and context limits, tool-call caps, step usage and redacted tool-call records in the step drawer.
- The promotion gate covers agent pins and tool credential scopes through `IAgentPinResolver`. Studio has an Agent step with a Published-only picker.
- Tests: 16 backend suites (about 1,950 tests) and Console 927/927 pass. No migration, no orchestration change.
- Follow-ups: tool calling for the real providers; separate message roles; configurable caps; a SQL-level test for an unresolvable pinned tool; whether agent pins may cross projects. The golden-path test calls api.github.com, so it fails offline.
- Studio help: the Project toolbar group is described (project scoping follow-up).

## 2026-11-12: Project scoping
`361234f` merges `feat/project-scoping`. Chunk `build-project-scoping`: Architect approved first time, built by Nightshade.
- The project scope lives in the URL (`?projectId=`, the Runs pattern); `ProjectContext` and `console.selectedProjectId` are removed. "All projects" is explicit and goes to the server as an unscoped query. `ProjectsPage` no longer auto-selects; the selector is also on Dashboard, Queues and Assets.
- Owner follow-up, `0b9aec3`: nav links carry the current project to scoped pages (Projects opens `/projects/:projectId`).
- Console 905/905, build passes. Help pages updated: getting-started, projects, dashboard, queues, assets.
- Pending: fix `workflow-studio.md` wording after `build-agent-invoke` merges (owner: yes).

## 2026-11-11: Asset secrets and step payload hardening
`c448d26` merges `feat/asset-secrets`. Chunk `build-asset-secrets`: Architect Keystone (Opus), 2 revision cycles, built by Maria Hill (backend) and Jimmy Woo (Console), security review by Sentinel-Secrets (approved on its third review; every blocking fix re-reviewed).
- Text assets can be marked secret (migration 0036): write-only, 8-character minimum, withheld in every Assets read.
- The Runner records which bound assets are secret (optional field on the recorded lookup; orchestration unchanged; replay tests for old and new history shapes).
- The Gateway masks secret values by value in step details, run detail, timeline and approval inbox, and removes query strings from web addresses; fail closed.
- Tests: Gateway 666/666, Assets 87/87, Agent Runner 271/271 (includes a real-engine sub-workflow test), Console 895/895.
- **Apply:** `--seed` (0036), then restart the services.
- **Owner decisions:** accept the at-rest limits for now; keep the 8-character minimum; leave legacy sub-workflow runs fully withheld for now (the H-1 follow-up is parked). Deployment docs must grant the Gateway SELECT on `[dt].Instances`.

## 2026-11-11: Integration tests need their own database
`631e1e4`: `tests/Shared/TestDatabase.cs` no longer falls back to `AgentPlatformDev`. Integration tests stop with a message unless `AGENTPLATFORM_TEST_DATABASE` names a test database, and they always refuse `AgentPlatformDev`. Test runs that fell back to it had created about 4,000 test tenants, cleaned up the same day (backup `AgentPlatformDev_before_user_cleanup_20261111.bak`). For your own runs, `AgentPlatformTest` exists and is migrated; see docs/local-development.md.

## 2026-11-11: Swyft brand
`ec86101` merges `feat/console-brand`. Chunk `build-console-brand`: Architect-Brand, approved first time, built by Black Knight.
- **Name and logo:** Swyft with the chip logo, a divider and the name in the header; title, favicon, sign-in page and guide renamed.
- **Theme:** Red & Gold tokens for light; graphite with a gold accent for dark; the same red band with a gold rule in both. Fonts bundled from pinned `@fontsource` packages.
- **Owner follow-ups, applied on master straight after the merge:** blue info tone for Running badges, the run graph's running state and informational alerts; gold for the Studio approval step; woff2-only fonts (6 files, about 88 kB, instead of 12).
- Contrast: every pair passes AA in both modes. Console 875/875; the build passes.
- Open: Studio's right panel may clip at 1440 px (not checked on master before the brand).

## 2026-11-11: Run visualizer and run step details
`cddd533` merges `feat/run-step-details`, which contains `feat/run-visualizer`; the owner asked for both to land together.
- **Run visualizer** (`build-run-visualizer`, Architect-Viz, approved first time, built by Songbird): run detail draws the run on the read-only canvas of its pinned version, with an eight-state overlay, taken edges, linked selection and a step details drawer. Studio editing is unchanged.
- **Run step details** (`build-run-step-details`, Architect-Steps, 1 revision cycle, built by Rick Jones and Misty Knight, security review by Sentinel-Steps): a new on-demand route serves each step's input, output, attempts and LLM usage, redacted. Migration 0035 adds a nullable `NodeKey` to `observability.CostLedger`. The security review found that secrets inside JSON held in string values passed redaction (B1); fixed in `a19c16e`, verified by tests, not re-reviewed by the security agent.
- Tests: Gateway 540/540, LLM Gateway 58/58, Agent Runner 265/265, Observability 31/31, Console 874/875 on master with the known `TestRunDialog` flake (passes alone).
- **Apply:** run the migration tool with `--seed` (0035), then restart the services.
- **Follow-ups (owner decisions):** a secret flag for Text assets; mask asset values or drop query strings in step input Url properties; looser `Basic` matching; 400 versus 404 for a non-numeric `visit`; a browser test of the drawer against the real route; whether sub-workflows get their own run identity.

## 2026-11-11: Tenant switcher
`90fdff4` merges `feat/tenant-switcher`. Chunk `build-tenant-switcher`: Architect Nighthawk (approved after one revision cycle), security review by Northstar, built by Quasar (Gateway, seed) and Spider-Woman (Console).
- **Gateway:** a memberships endpoint, plus a dev-only, membership-checked tenant switch and dev user listing, with real-database tests (477/477 Gateway).
- **Header:** a tenant menu on the right, through a single `switchTenant` auth seam. `useProjects` refetches on tenant change (security finding F1).
- **Owner changes:** the project selector moved into the Projects and Workflow Studio pages; the user menu holds Help, Theme and Sign out; System is the default theme (follow-up commit after the merge).
- **Dev sign-in:** by name, with no IDs.
- **Dev seed:** `DevSeed/0003` adds a second tenant and persona users. Apply it to AgentPlatformDev with `--seed`.
- Console 810/810, and the build passes. Guide pages getting-started, dashboard, projects and updating-the-docs updated.
- **Follow-ups for `build-console-sign-in`:** replace the dev switch with the OIDC acting-tenant mechanism, log successful switches, don't carry over the token-renewal pattern, and add a forged-bearer negative test.

## 2026-11-11: Code viewer
`95b00d7` merges `feat/code-viewer`. Chunk `build-code-viewer`: Architect Blue Marvel, built by Ka-Zar, approved first time.
- **Viewer:** a shared, syntax-coloured `CodeBlock` and `JsonView`, with token-based colours that are AA in both themes, on-demand languages and no new packages.
- **Live config Structure view:** rebuilt with type badges, markers, safe links and code blocks.
- **Adopted** across Live config, Studio View config, run Input and Output, approvals and asset previews. Five guide pages were updated.
- **Tests:** Console 792 of 792. Main bundle +4.8 kB gzip.
- **Owner decisions:** the bundle size and the node-type colours are accepted.

## 2026-11-11: Agents pin only published tools
`6b1a3ac` merges `fix/refuse-draft-tool-pins` (owner decision 2026-11-11). The change was made by the coordinator, not through an Architect gate.
- **Rule:** saving an agent draft is refused when any pinned tool version is not Published, so the content an agent's reviewer approves cannot change underneath them. SQL already refused publishing an agent with a Draft pin.
- **Tests:** AgentCatalog 134 of 134 and Gateway agent catalog tests 53 of 53, on an isolated database through `AGENTPLATFORM_TEST_DATABASE`. One Gateway test that pinned a Draft tool was updated.

## 2026-11-11: In-app user guide
`ee34fbf` merges `feat/user-docs`. Chunk `build-user-docs`: Architect Black Cat, built by Silk, approved after 1 revision.
- **Guide:** `/help` with a table of contents, search, deep links, print styles and 12 Markdown pages. Raw HTML is not rendered.
- **Links:** a "?" link on every page and the Studio toolbar. Help and Docs go to `/help`, with `VITE_DOCS_URL` as an optional override.
- **Rule:** `CLAUDE.md` now asks every user-visible change to update its guide page.
- **Tests:** Console 761 of 761. Ten guide claims were checked against code.
- **Follow-ups:** check the remaining guide sentences as each area changes.

## 2026-11-11: Agent catalog hardening
`894d497` merges `fix/agent-catalog-hardening`. Chunk `build-agent-catalog-hardening`: Architect Archangel, built by Iron Lad, reviewed by Hyperion (security). Approved with no revision.
- **Tool maker-checker:** `tools.publish` (Admin, Project Owner, Approver). The author of a writing or credentialed tool version cannot publish it, or an agent pinning it.
- **Publish what was reviewed:** an `ETag` and `If-Match` on both publish routes (428, 400, 409).
- **Frozen tool identity:** the tool name and description are captured at publish (migration 0034, with a backfill).
- **Tests on any database:** `AGENTPLATFORM_TEST_DATABASE`, read by every test project through `tests/Shared/TestDatabase.cs`; the overlay recipe is retired. The persona tests look up roles by name, so the backend suite has no known failures.
- **Tests:** the full backend suite on an isolated database. Three kill-and-restart timing tests failed under SQL login stalls and passed when re-run alone.
- **Follow-ups:**
  - connector-declared side effects (tier 12);
  - a publish UPDATE predicate on the row version;
  - archived-tool publish;
  - a rename path must bump the version token;
  - `tools.publish` in the Console matrix when Library ships.

## 2026-11-08: Console permission gating
`6421b0c` merges `feat/console-permission-gating`. Chunk `build-console-permission-gating`: Architect Iceman, built by Spectrum, approved first time.
- **Permission matrix:** one file maps every Console action to its permission code, and every gate uses `useCanDo`.
- **Hidden by permission:** New queue; asset create, edit and delete; project create, edit and archive; persona assign and revoke. A read-only note shows where nothing is allowed.
- **Configuration:** `.env.development` carries the header and footer dev defaults. CI sets real values from repository variables, the tag or commit, and the run number.
- **Tests:** Console 734 of 734 in 3 of 4 runs. The fourth had one failure, from the known flakiness under load.
- **Follow-ups:**
  - The owner creates the `CONSOLE_ENVIRONMENT_NAME` and `CONSOLE_DOCS_URL` repository variables and supplies the real docs URL.
  - Actions that share one code cannot be tested one at a time.

## 2026-11-08: Console design system
`84ac4e7` merges `feat/console-design-system`. Chunk `build-console-design-system`: Architect Sentry, built by Moon Girl, approved after 1 revision.
- **One global look:** semantic tokens in `tokens.css`, shared button, toolbar and tab classes, and `src/components/ui` used by every page and the Studio toolbar.
- **Header and footer:** an app header (tenant, environment badge, user menu, Help) and footer (version and build, environment, status placeholder, Docs).
- **Danger style** on every destructive confirm.
- **Hidden by permission:** queue Add item and Re-queue, and the Studio chat panel.
- **Style guide** at `/dev/ui`. Muted text is darkened for AA contrast.
- **Tests:** Console 714 of 714. The one-token restyle was proven in a browser. Browser specs were not run.
- **Follow-ups (`build-console-permission-gating`):** hide the remaining actions by permission, and set the `VITE_*` defaults in `.env` with real values in CI.

## 2026-11-08: Agent catalog
`7ffd8b7` merges `feat/agent-catalog`. Chunk `build-agent-catalog`: Architect Kitty Pryde, built by Shang-Chi, reviewed by Ghost Rider (security). Approved after 1 revision.
- **Schema:** the `agents` schema (migration 0033), with triggers that keep Published versions immutable and one draft per definition.
- **Contracts:** the §21 reader and writer interfaces.
- **Gateway:** Agents and Tools controllers, with four new permissions.
- **Maker-checker** for agents with writing or credentialed tools. Connector types are checked against the registry, and secrets are refused.
- **Tests:** AgentCatalog 114 of 114, Gateway 464 of 464, on an isolated database.
- **Follow-ups (owner: merge now, fix after):** `build-agent-catalog-hardening` covers:
  - tool maker-checker;
  - publish with a version check;
  - frozen tool identity per version;
  - the IdentityAccess tests by role name;
  - a configurable test database.

## 2026-11-08: Queue operations
`510cc84` merges `feat/queue-operations`. Chunk `build-queue-operations`: Architect Adam Warlock, built by Wiccan (backend) and Hellcat II (Console), reviewed by Speedball (QA). Approved after 1 revision. The owner's "option B" change (`cfb6662`) was made by the coordinator after approval, because agents were stopped by the monthly spend limit. It passed the queue suite twice (39 of 39) on an isolated database, with no re-review.
- **Closes** Bishop's G7–G10: add item, re-queue, failure reasons, paging and polling.
- **Re-queue:** one conditional, tenant-scoped UPDATE for Failed or Abandoned items. It needs `queues.manage`, resets retries and keeps the last error.
- **Stale claims:** retried while retries remain; marked `Abandoned` instead of `Failed` once they run out, keeping the dead worker's claim so a late reply is refused.
- **Items API:** a status filter and `{ items, totalCount, page, pageSize }`; queue summaries gain `abandonedCount`. Migration 0032 updates the `Abandoned` description.
- **Console:** add item, re-queue, last error and times, a filter, paging, and polling that merges by item.
- **Tests:** real-SQL races, a fake-clock sweep for both the retry and the abandon path, QueuesService 39 of 39, Gateway 417 of 417, Console 674 of 674.
- **Follow-ups:**
  - Add a test that runs the sweep, a re-queue and a late Complete at the same moment.
  - Hide queue buttons without `queues.manage` (`build-console-design-system`).

## 2026-11-08: Platform dashboard revision
`13a24e0` merges `fix/platform-dashboard`. Chunk `build-platform-dashboard`: Architect Wong, built by Hellcat (backend) and Rogue (Console), reviewed by Banshee (observability). Approved on revision cycle 2, which clears the first of the two Needs Revision chunks.
- **Closes** Cable's G1, G3–G6 and G8–G11. G2, G7 and G12 were already closed by permission enforcement, tenant guards and spec §19.
- **Project filter:** the summary takes an optional project, which scopes run counts only.
- **Counting:** in-flight counts are current; finished counts are windowed by completion time.
- **New figures:** a true approval median, queue abandoned count and average processing time, and 64-bit token sums.
- **Console:** the card is now "Recorded sessions".
- **Spec §19:** the owner ratified `abandonedCount` and `averageProcessingSeconds`, and the median counts only person-resolved tasks.
- **Tests:** 10 real-SQL tests with hand-computed values. Gateway 417 of 417.
- **Follow-ups:**
  - Make the Gateway test database name configurable; today the tests write into `AgentPlatformDev` without an overlay.
  - Add per-family timing logs and cancellation.
  - Fix the flaky Console suite (`build-console-module-tests`).

## 2026-11-08: Permission enforcement
`2f15809` merges `feat/permission-enforcement`. Chunk `build-permission-enforcement`: Architect Sersi, built in three phases by Hercules (backend), Moondragon (redaction) and Firestar (Console), with security (Elektra) and QA (She-Hulk). Approved after 1 revision.
- **Personas decide:** database personas are now the only authorization authority on the Gateway and Registry.
- **Migration 0031** seeds `workflows.view`, `workflows.author` and `workflows.promote`.
- **Gateway:** one `IPermissionChecker` handler serves every policy. Cancel follows `runs.cancel`, rerun has its own policy, and Studio routes are gated.
- **Registry:** every route except the webhook is checked, and maker-checker is kept.
- **Tokens and Console:** `PlatformRoles`, Operator and the token role claim are removed. The Console gates on `permissionCodes`.
- **Redaction:** Gateway run data is redacted through the shared filter.
- **Trigger stopgap:** a trigger may start only its own workflow.
- **Route guards:** route-enumeration guards on both hosts.
- **Tests:** Gateway 394, Registry 191, IdentityAccess 28 of 30 (the known seed-ID failures), Console 620.
- **Follow-ups:**
  - Hide the Studio chat panel without `workflows.author`.
  - Owner decision on open reads.
  - Catch `Bearer <token>` in the redaction filter.
  - Remove the trigger stopgap in `build-identity-provider`.

## 2026-11-08: Console module fixes
`ee59b27` merges `fix/console-module-fixes`. Chunk `build-console-module-fixes`: Architect Mantis, built by Okoye, approved after 1 revision. Closes Bishop G11–G14.
- **Asset creates:** `IAssetCreator` adds create-only writes. `AssetAlreadyExistsException` gives 409, decided by the unique index, and `AssetInvalidInputException` gives 400.
- **Console Assets:** Edit, create without overwrite, row-scoped delete with confirmation, and validated forms.
- **Projects:** Archive asks for confirmation.
- **Spec:** §17 records `IAssetCreator`.
- **Tests:** 25 new Console tests (22 fail against the old code), 7 real-database asset tests, and 13 controller tests.
- **Follow-ups:**
  - A danger style for confirm buttons.
  - Browser coverage in `build-console-module-tests`.

## 2026-11-07: Studio run polish
`a3958b3` merges `feat/studio-run-polish`, and `63b398a` updates the Release console browser test for the new dialog. Chunk `build-studio-run-polish`: Architect Namor, built by Squirrel Girl, approved first time.
- **Test run dialog:** a JSON input that is checked before sending, remembered per workflow for the session, and run with Enter.
- **Checks:** a warning when the canvas has edits not in the version promoted to Dev, offering Promote… or "run the promoted version anyway". When nothing is promoted, it offers the release page instead of an error.
- **Tidy-ups:** Save version is disabled while the draft loads. The unused `runVisuals` prop and run badge are removed, and the stale `useRunTimeline.ts` header is fixed.
- **Tests:** 581 Console unit tests (one run had a single failure that did not reproduce), the build, and a real-stack browser test on an isolated database.
- **Housekeeping:** the finished chunk test databases (`AgentPlatformExec`, `Rel`, `Inbox`, `Sync`, `Polish`) were dropped at the owner's request.
- **Follow-up:** identify the intermittently failing Console unit test (`build-console-module-tests`).

## 2026-11-07: Spec reconciliation
`95f1379` merges `docs/spec-reconciliation`. Chunk `build-spec-reconciliation`: Architect Havok, built by Jubilee, approved after 1 revision. Planning only: no code, no migration.
- **Spec §1 and §4:** the nav groups, the Release console split and the `release-overview` read are recorded. The approval resolve key is the task plus the page load.
- **Spec §§15–17:** `IProjectService.UpdateAsync`, `IWorkQueueManagementService` and `IAssetManagementReader` are added. §16 defines manual re-queue and retry history.
- **Spec §19:** one summary call, a read-only tenant-scoped SQL exception guarded by tests, a `DateTimeOffset` window, the "Recorded sessions" card, and cost ledger ownership corrected to the LLM Gateway. The new metric rules are marked proposed.
- **Spec §22 and §23:** the cancel, rerun and approval-creation behaviour, migration `0030`, the known limits and the status mapping are written down. §23 points to where each confirmed default lives.
- **Atlas §§02–04 and two briefs** are aligned with the spec.
- **Follow-ups (ledger Escalation log S1–S7):**
  - The owner decides the dashboard rules, the narrower rejection rule, whether `Abandoned` is ever written, and whether re-queue clears the last error.
  - Dashboard bugs G1–G11 go to the dashboard revision.
  - The `runs.cancel` mismatch goes to `build-permission-enforcement`.

## 2026-11-07: Approval inbox
`b77aee6` merges `feat/approval-inbox`. Chunk `build-approval-inbox-ui`: Architect Gorgon, built by Tigra, approved first time.
- **Inbox:** the pending view shows the real assignee, workflow and version, step, SLA and run link. A review dialog shows the run input and preceding output. A resolved view shows the decision, resolver, comment and time.
- **Errors and roles:** 403, 404 and 409 are clear states, and Approvals is hidden from the nav for roles other than Approver and Admin.
- **Run detail:** the waiting banner names the real assignee.
- **Dev text:** `dev-approver` and the 503 text are gone.
- **Tests:** vitest 552 of 552. Real-stack Playwright 4 of 4: approve, reject ends `Cancelled`, Viewer has no link, and the two-session race with exactly one winner.
- **Follow-ups:**
  - Align spec §1's idempotency wording (`build-spec-reconciliation`).
  - Gateway redaction of the approval run input and output (`build-permission-enforcement`).

## 2026-11-07: Release console, Studio split
`b12d733` merges `feat/release-console`. Chunk `build-release-console`: Architect Crystal, built by Karnak (backend) and Triton (UI), approved after 2 revisions.
- **Release > Environments:** shows what is live in each environment. A workflow release page has Live config, Versions, Promotions and Triggers tabs.
- **Studio:** keeps editing, with a reduced toolbar: Test run, Promote…, and a "Restore a recent version" menu.
- **Moved panels:** one copy each.
- **Registry:** one new read endpoint, `GET /api/v1/workflows/release-overview`. No migration.
- **Review:** caught a `.gitignore` rule (`[Rr]elease/`) that hid all new `src/release` files from git; it is fixed with a negation.
- **Tests:** WorkflowRegistry 125 of 125 on a real database, Console vitest 536 of 536 (552 after the inbox merge), and the browser test passed on an isolated stack.
- **Follow-ups:**
  - Restore the Test run JSON input, the unsaved-edits warning and the "nothing promoted" shortcut.
  - Add a sort column on `ref.EnvironmentCodes`.
  - Disable Save version while the draft loads.
  - Remove the unused run-badge code and fix the stale `useRunTimeline.ts` header.
  - Add an HTTP-level test of the overview route.
  - Add a pending-promotion marker (`build-promotion-review`).

## 2026-11-07: Execution console and grouped navigation
`8ab63b8` merges `feat/execution-console`. Chunk `build-execution-console`: Architect Black Bolt, built by Medusa, approved after 2 revisions.
- **Left nav:** regrouped from one definition: Overview, Build, Execution (Runs, Approvals, Queues) and Configure. The Release group is one more entry.
- **Execution > Runs:**
  - run list with server-side filters held in the URL, an explicit "All projects" choice, cursor paging and a Start run dialog;
  - run detail on the shared timeline;
  - Cancel and Run again, shown only where the run's state allows them;
  - live refresh that stops at a final state.
- **Shared runs client:** the §22 `IWorkflowRunControlClient` is implemented on Studio's `runsClient.ts`, and Studio's run panel gained Cancel.
- **Tests:** vitest 513 of 513 passed. A real-stack Playwright test (start, watch, cancel, run again) passed against an isolated database.
- **Follow-ups:**
  - Remove the stray test workflow `3ef6aa66-…` from `AgentPlatformDev`.
  - `build-approval-inbox-ui`: remove the dev-only inbox text.
  - Document the older helpers in Studio's `runAndTriggers.test.tsx` and `runView.test.ts`.
  - Seed a second dev user so separate-approver promotion can be tested.

## 2026-11-07: Run status recorded as it happens
`4e160c6` merges `feat/run-status-sync`. Chunk `build-run-status-sync`: Architect Echo, built by Sunspot, approved after 1 revision.
- **Problem confirmed:** runs nobody opened stayed `Running` after the engine finished them. Opening a run saved the time of the read as the finish time.
- **Fix:** the Runner now writes Running, Paused, Retrying and final statuses as they happen. A terminal guard in SQL stops a finished status being overwritten.
- **List refresh removed:** run lists no longer refresh status as they load, and the 50-row cap went with it.
- **Repair tool:** `WebApiGateway.RunStatusRepair` fixes old stale rows. It is a dry run by default.
- **Tests:** 1,131 of 1,134 backend tests passed. No migration.
- **Follow-ups:**
  - Decide whether a run ending on a Failed terminal node should be `Failed` instead of `Completed` with Succeeded=false.
  - Decide whether to run the repair on `AgentPlatformDev`.

## 2026-11-06: Tenant-isolation bypasses marked
`966d7f5`, from the owner's session. Every tenant-isolation bypass is now marked, and the Multi-Tenancy convention test is fixed.

## 2026-11-06: Approvals end to end, cancel, run again
`3dd613c` merges `feat/run-operations`. Chunk `build-run-operations`: Architect Longshot, built by Forge, approved after 1 revision.
- **Approvals now work:** before this, the Runner's call to create an approval task got 401, so no task was created and the run failed with a misleading decision-node error.
- **Authentication:** the Approvals API requires it, the Runner uses a service token, and service tokens can't resolve tasks.
- **Gateway:** the real approvals client replaces the 503 placeholder, with an inbox filtered to what the caller may resolve.
- **Cancel:** cooperative, from every non-terminal state, including child sub-workflows. A rejected approval ends `Cancelled`.
- **Run again:** linked to the source run, using the currently promoted version.
- **Run list:** filters and enriched rows.
- **Migration:** `0030_RunOperations_*` adds `execution.RunCancellationRequests`, `RunHistory.RerunOfRunId`, the `Cancelled` approval status and the `runs.cancel` permission.
- **Follow-ups:**
  - Confirm that rejection ends `Cancelled`.
  - The `runs.cancel` grant (Admin, Project Owner, Author) differs from the current policy (Operator, Admin).
  - §22 promises a redaction that doesn't exist.
  - Approval email blocks task creation.

## 2026-11-06: Project IDs validated on writes
`5d34093` merges `fix/tenant-guards`. Chunk `build-tenant-guards`: Architect Warpath, built by Thunderbird, approved after 1 revision.
- **Project checks:** queue create, all six asset writes and project metrics refuse a missing or foreign project ID with the same 404.
- **Duplicate queue names:** return 409 instead of 500.
- **Follow-ups:**
  - Workflow create and chat-session create still don't validate the project ID.
  - The database has no composite (TenantId, ProjectId) foreign key.
  - Rows written before this fix have not been audited.

## 2026-11-05: Promotion rules per environment; credential scopes
`398dfcd` and `43e10f4`, from the owner's session.
- **Promotion rules:** whether an environment needs a separate approver comes from `ref.EnvironmentCodes.RequiresSeparateApprover` (migration `0028`).
- **Promotion gate:** a server-side gate with `promotion-check`.
- **Credential scopes:** `registry.AllowedCredentialScopes` (migration `0029`).
- **Fixes:** autosave data loss and retries.

## 2026-11-04 to 2026-11-05: Workflow Studio wave 2
`eb95367`, `6d22088` and `7f55dc9`, from the owner's session.
- Real runs from Studio, data mapping between nodes, triggers (cron and webhook), and collaboration (comments and activity).
- Delete workflows from the UI, and named dev-stack windows.
- Rollback tenancy, HTTP nodes and sub-workflow limits.

## 2026-11-02: Runner control flow; Studio wave 1; Registry versions
`85e39fb`, `2ef49e8` and `d960b2a`.
- **Runner:** wait, fork/join, for-each, sub-workflow, retry/timeout and webhook nodes.
- **Studio:** canvas power-editing, versions, AI preview and the node library.
- **Registry:** version history, restore, promotion status and optimistic concurrency.
- **Also:** Studio node layouts are saved (`studio.WorkflowLayouts`), and chat-session access is enforced.

## 2026-11-01: Studio usability
Autosave as a draft, edit project and workflow, zoom and vertical layout, real tenant and user names, CORS fix, and AI edit validation.

## Before 2026-11-01: Foundation, tiers 0–4
All approved in the ledger.
- **Tier 0:** walking skeleton.
- **Tier 1:** data model and migrations, multi-tenancy, observability, devops.
- **Tier 2:** Workflow Registry, Credential Broker, LLM Gateway, Agent Toolkit, Approvals, Agent Harness, Agent Runtime, Web API Gateway; Agent Runner executor (tier 2.5).
- **Tier 3:** Console UI and Workflow Studio.
- **Tier 4:** Projects, Queues, Assets, Identity and Access.
- **Shipped without passing review, now Needs Revision:**
  - the platform dashboard metrics (`c21c4ac`, `0699be8`);
  - the Console orchestrator modules (`724ae97`, `c21c4ac`).
