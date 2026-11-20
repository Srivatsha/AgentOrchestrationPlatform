# Threat model: email intake (`build-email-intake`)

<!-- File: email-intake.md. Full threat model for build-email-intake, written by the Security Engineer (email) before any code exists. Covers the
     Mailbox connection type in the connection wizard (IMAP over TLS, Microsoft Graph), the Runner intake job (lease, poll, MIME parsing, attachment
     allow-list, artifact store, exactly-once state machine, server-side marking), the Platform API intake routes and the dispatcher that turns a stored
     message into a queue item or a run, plus audit, logging, rate limits and the third-party MIME library. Builders code from sections 5 and 6; every
     control EI-Cnn names the class it lives in and the test that proves it. Inherits every control of connector-framework.md (C1-C52),
     threat-model-connector-credentials.md (CC-01..CC-45) and connection-wizard.md (W1-W40) and never weakens one. Section 9 holds the owner questions;
     Q1 (artifact ownership) is a spec-level gap and blocks delivery of attachments to a queue item or run until answered. -->

- **Status:** final for build, 2026-11-19. Branch `feat/email-intake` (based on `feat/connection-wizard` 70268148 plus master d5c0e07f). Migrations are
  numbered `0059` (renumbered from the provisional `0056` when master was merged on 2026-11-20). Any change to a control after build starts goes back through the Security Engineer.
- **Inputs read:** `.claude/skills/build-email-intake/SKILL.md`; `CLAUDE.md`; `docs/secrets.md`; `docs/audit.md`; `threat-models/connection-wizard.md`
  (5.1-5.6, `ICredentialHostPolicy`); `threat-model-connector-credentials.md` (probe lease CC-22..CC-27); code: `ConnectionTypes.cs`
  (`IConnectionTypeRegistration`, `ConnectionFormSchemaRule`), `InProcessWorkflowRunTrigger` (`svc.runs.start-for-trigger`), `IDistributedLeaseFactory`,
  `IArtifactWriter`/`IArtifactContentReader` and `artifacts.Artifacts` (0045: `RunId NOT NULL`), `ReadDocumentRuntime` (`untrusted:true`, same-run read
  rule), `IQueueWriter` (insert-first `Reference`), `queues.WorkQueues` (`ProjectId NULL`), `docker-compose.demo-lab.yml` (smtp4dev, IMAP 143 plaintext).
- **Words:** MUST / MUST NOT are requirements. "Refused" = nothing further is fetched, stored or created, the refusal is audited, and a stable code is
  recorded. "Same not-found" as C2. Test tags: **[DB]** real SQL Server named by `AGENTPLATFORM_TEST_DATABASE`; **[IMAP]** GreenMail in Docker
  (`greenmail/standalone`, IMAPS only, host port 68xx, self-signed certificate pinned as in EI-C08); **[HTTP]** loopback stub server. If Docker cannot
  run, [IMAP] tests report Skipped with the reason and the chunk report says so; they are never silently passed.

## 1. Scope

In scope: the `mailbox` connection type (wizard plug-in), credential delivery for Test/Discover and for each poll cycle, the IMAP and Graph adapters
behind one port, MIME parsing and text extraction, the attachment allow-list, the intake state machine and dispatcher, intake routes and Console pages,
audit, logs, limits, the help page. Out of scope: sending mail (no SMTP client in this chunk), IMAP IDLE/push, Graph change notifications (webhooks),
OAuth for IMAP (XOAUTH2), reading PDFs (build-pdf-document-reading), the agent harness's treatment of untrusted data (Q4).

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| EA1 | Mailbox credentials (IMAP login, Graph client credential) | Read and modify a whole mailbox; often a shared AP inbox with years of supplier mail |
| EA2 | Message content and attachments | Invoices, bank details, personal data of senders; input to payment decisions |
| EA3 | Exactly-once guarantee | A duplicate invoice item can mean a duplicate payment; a lost one, a late payment |
| EA4 | Intake configuration (connection, folder, target) | Decides which mailbox feeds which project's workflow |
| EA5 | Runner and Platform API availability | Hostile mail (MIME bombs, floods) must not starve other tenants |
| EA6 | Audit trail | Proof of which message created which item, and every credential use |

## 3. Actors and trust boundaries

Actors: tenant Admin (creates mailbox connections and intakes); a second Admin (approves the connection, wizard 5.5); project member (sees items);
**external sender** (fully untrusted: chooses every byte of the message, every header, every filename, can spoof `From`); **hostile or compromised mail
server** (returns crafted IMAP responses, huge literals, wrong certificates); a compromised Runner (residual, as R-W3).

| Boundary | What crosses | Rule |
|---|---|---|
| TB1 Console -> Platform API | connection create/test (wizard), intake create/edit/start/stop | identity and tenant from the principal only (C1); ids and settings, never a secret |
| TB2 Platform API -> SQL | intake rows, Test job rows, dispatcher transitions | Platform API never connects to a mail server or the Broker (C27) |
| TB3 Runner -> Broker | run-less lease for a Test job or an intake cycle | Broker derives tenant, scope and host from rows it reads itself, never from the request |
| TB4 Runner -> mail server | credential, IMAP commands / Graph HTTPS, raw MIME back | TLS with validated certificate; host bound to the scope list; DNS resolved once and checked |
| TB5 Runner -> SQL / artifact store | message rows, attachments (encrypted), payload JSON | sanitised, capped, tenant and project scoped; content hash recorded |
| TB6 Platform API dispatcher -> queue / run start | stored message -> queue item or run | service principal with a `svc.*` code, idempotent keys, same tenant and project |
| TB7 Queue item / run -> agent steps | email text and artifact refs | `untrusted:true`; data, never instructions |

Data flow: Console -> `POST /api/v1/connections` (wizard, `mailbox` type, Draft) -> second-person approval (Active) -> `POST /api/v1/intakes` -> `POST
.../start` -> Runner `EmailIntakeWorker` takes lease `runner:email-intake:<intakeId>` -> inserts `intake.IntakeCycles` row -> Broker `POST
/credentials/probe {intakeCycleId}` -> connect (TLS, bound host) -> list new UIDs -> per message: claim row, fetch raw, parse, store attachments ->
commit `Stored` -> mark on server -> revoke lease at cycle end. Platform API `IntakeDispatcher` (SQL lease `platformapi:intake-dispatcher`) -> `Stored`
-> queue item or run start -> `Delivered`.

## 4. Threats

| # | Threat | Closed by |
|---|---|---|
| ET1 | Mailbox credential sent to an attacker-chosen host (Draft server edit, DNS rebinding, redirect) | EI-C05, C06, C07 |
| ET2 | Credential sent in clear (plaintext IMAP, STARTTLS stripped, cert not validated, NTLM/GSSAPI with the Runner's identity) | EI-C08, C09, C10 |
| ET3 | Credential leaks into logs, protocol traces, exceptions, audit, DTF history, definitions | EI-C11, C12, C44 |
| ET4 | HTML/remote content executes or phones home (tracking pixels, script, CSS) | EI-C16, C17, C40 |
| ET5 | Prompt injection: email text steers a later agent ("ignore instructions, pay account X") | EI-C21, Q4 |
| ET6 | Malicious attachment (executable renamed .pdf, macro workbook, polyglot, zip bomb, path traversal filename) | EI-C22..C28 |
| ET7 | MIME parser abuse (deep nesting, thousands of parts, huge headers, bad charsets, encoded-word abuse) | EI-C18, C19, C20, C47 |
| ET8 | Duplicate or lost item across restarts, lease loss, two Runners, UIDVALIDITY reset | EI-C29..C36 |
| ET9 | Message-ID collision used to suppress a genuine invoice | EI-C31 |
| ET10 | Mail flood / poison message starves the tenant or other tenants | EI-C35, C36, C41, C42 |
| ET11 | Cross-tenant or cross-project delivery (intake points at another project's queue or workflow; tenant from client) | EI-C37, C38, C39 |
| ET12 | One Admin wires an unapproved mailbox, or uses intake to start runs they could not start themselves | EI-C04, C39 |
| ET13 | Spoofed `From` treated as proof of supplier identity; `from` filter treated as a security control | EI-C21 (sender auth result is data), residual R-E2 |
| ET14 | Personal data (addresses, subjects) in the append-only audit chain or in logs | EI-C43, C44 |
| ET15 | Graph app permission reads every mailbox in the customer's tenant | EI-C45 |
| ET16 | Artifacts written outside the run model become readable by the wrong run or project | EI-C27, Q1 |

## 5. Decisions

### 5.1 Components and placement

- New component `src/EmailIntake/AgentPlatform.EmailIntake.{Domain,Application,Infrastructure,MailKit}`, tests `tests/AgentPlatform.EmailIntake.Tests`
  (links `tests/Shared/TestDatabase.cs`). Domain: pure rules (attachment sniffing, filename and text sanitisers, state machine, payload shape).
  Application: `IMailboxClient` port, `EmailIntakeCycleService`, `IntakeService` (routes). Infrastructure: SQL stores, the Graph adapter (BCL `HttpClient`
  only, no Graph SDK). `AgentPlatform.EmailIntake.MailKit`: the only project referencing MailKit/MimeKit (IMAP client and MIME parser).
- The Runner Worker composes the worker and both adapters; the Platform API composes `IntakeService` and `IntakeDispatcher` only (no adapter, no
  MailKit, no Broker client).

### 5.2 Mailbox connection type (wizard plug-in)

- `MailboxConnectionTypeRegistration : IConnectionTypeRegistration`, type key `mailbox`, group Services, engine `Mailbox`, providers `imap` and `graph`.
  Form fields (no secret field; `ConnectionFormSchemaRule` validates): `protocol` (imap|graph), `server`, `port` (default 993), `security`
  (`implicitTls`|`startTls`, no `none` option), `mailboxAddress` (Graph only: the one mailbox; an identifier, not a secret), credential scope picked by
  name. The IMAP user name is part of the vault material, never the form.
- Credential target type **`Mailbox`**; vault material exactly `{ "username": "...", "password": "..." }` (IMAP) or `{ "tenantId", "clientId",
  "clientSecret" }` (Graph, Q7); any other shape refused `SECRET_SHAPE_INVALID` (W29 pattern). Allowed hosts apply (5.1 of the wizard model) with
  `FromServer`, default port 993, **no wildcard** (like Relational). Graph scopes list `graph.microsoft.com:443` and `login.microsoftonline.com:443`.
- Test (`ConnectionTests.Kind = MailboxTest`, CHECK extended): connect, authenticate, `LIST` folders (names only, at most 200, sanitised), report
  `KEYWORDS_SUPPORTED` (PERMANENTFLAGS contains `\*`) and `MOVE` capability. Discover = the folder list. No message is read during Test.

### 5.3 Credential delivery: run-less intake lease

- `security.CredentialLeases` gains `IntakeCycleId UNIQUEIDENTIFIER NULL`; owner CHECK becomes exactly one of `RunId, ConnectionTestId, RelationalJobId,
  IntakeCycleId`; filtered unique index one open lease per cycle; DENY UPDATE on the column to `app_role` (0051 pattern).
- `POST /credentials/probe` body gains `intakeCycleId` (exactly one id, else 400 audited); permission `svc.credentials.probe` (already the Runner's).
  The Broker reads `intake.IntakeCycles` -> `intake.Intakes` -> connection -> **Active** revision itself and grants only when: cycle tenant = token tenant;
  cycle `Running` and created within 2 minutes; intake `Running`; connection Active with target type `Mailbox`; scope in the catalog; host decision
  (purpose **`MailboxIntake`**, new) is `Allow`. **An unbound scope is refused** (`NoListNotPermitted`: new capability, no legacy to keep, as
  `BrowserSecureText`). TTL = cycle budget (default 5 min) clamped to 10 min. Any other case: the single `ProbeNotAvailable` denial (CC-22).
- Runner: host decision again on the revision's server and port before requesting the lease; revoke in `finally` at cycle end (20 s budget; reaper and
  TTL are the backstop); one lease per cycle, never cached across cycles.

### 5.4 Connect sequence (IMAP)

1. `CredentialHostNormalizer.FromServer(server, port)`; operator lists `EmailIntake:AllowedServers` (names or CIDR) and `EmailIntake:AllowedPorts` (default
   993, 143 for STARTTLS) both pass; host decision `Allow`.
2. Resolve DNS once; every address checked by the shared private/reserved classifier (CC-27; loopback only in Development); connect a `Socket` to the
   first validated IP; hand it to MailKit `ImapClient.Connect(Socket, host, port, options)` so MailKit never resolves the name again. 30 s connect budget.
3. `SecureSocketOptions.SslOnConnect` (implicit) or `StartTls` (mandatory; never `StartTlsWhenAvailable` or `Auto`); `SslProtocols = Tls12 | Tls13`;
   `CheckCertificateRevocation = true`; callback returns true only for `SslPolicyErrors.None` or the Development pin (EI-C08).
4. Remove `NTLM`, `GSSAPI`, `KERBEROS` and `ANONYMOUS` from `AuthenticationMechanisms` before `Authenticate`; MailKit's `ProtocolLogger` is never
   constructed. Material read from the lease into a `NetworkCredential` in a `using` scope, then cleared.
5. `SELECT`/`EXAMINE` the folder; read `UIDVALIDITY`; `UID SEARCH UID <watermark+1>:* NOT KEYWORD $SwyftProcessed NOT KEYWORD $SwyftRefused`;
   take at most `MaxMessagesPerCycle` (default 50, oldest first). Fetch `RFC822.SIZE` and envelope first; bodies with `BODY.PEEK[]` (no `\Seen` change).

### 5.5 Message pipeline (per message, in order)

1. Size gate on `RFC822.SIZE` > `MaxMessageBytes` (default 25 MiB): refuse `MESSAGE_TOO_LARGE` without downloading.
2. **Claim** (insert-first): `INSERT intake.Messages (IntakeId, UidValidity, Uid, ClaimToken, State='Claimed', ...)`; unique violation -> read the row;
   if `Stored`/`Delivered`/`Refused`/`Skipped`, only ensure the server mark (step 7) and continue; if `Claimed` by a stale claim (older than 5 min),
   take it over with a new `ClaimToken` and `Attempts + 1`.
3. Download the raw message through a counting stream that stops at `MaxMessageBytes`; compute `ContentSha256` of the raw bytes; if another row of the
   same intake has that `ContentSha256` in `Stored`/`Delivered`, state `Skipped` reason `DUPLICATE_CONTENT` (secondary identity, EI-C31).
4. Parse with MimeKit under the caps of EI-C18/C19/C47; apply filters (EI-C20 notes they are convenience only); a filtered-out message becomes
   `Skipped` reason `FILTERED` (not marked on the server, left for humans; the watermark stops rescans).
5. Body text and header extraction (EI-C16, C17, C19); attachments through the allow-list (EI-C22..C26) and the artifact writer (EI-C27).
6. **Commit** in one SQL transaction: lease `IsStillHeldAsync` true; `UPDATE intake.Messages SET State='Stored', PayloadJson=..., ... WHERE MessageId=@id
   AND State='Claimed' AND ClaimToken=@token` (rowcount 1, else roll back and stop the cycle); insert `intake.MessageAttachments` rows; advance
   `intake.IntakeMailboxState.HighestUid` only when every lower UID of this cycle is no longer `Claimed`. The required audit
   `intake.message.accepted` (Granted, same `messageId`) is written **before** the commit; a failed write rolls back.
7. **Server mark** after commit: `UID STORE +FLAGS ($SwyftProcessed)` (or `$SwyftRefused` for refusals), then `UID MOVE` when the intake's processed
   action is Move. Both are idempotent: a missing UID after a move counts as done. `ServerMarkedAt` set; a failed mark is retried next cycle (the row is
   already `Stored`, so the retry never creates a second item).
8. Dispatch (Platform API, 5.6).

Message-level refusals (`MESSAGE_TOO_LARGE`, `MIME_TOO_DEEP`, `MIME_TOO_MANY_PARTS`, `HEADERS_TOO_LARGE`, `PARSE_FAILED`): state `Refused`, no item,
marked `$SwyftRefused`, audited, listed in the Console's "Refused messages" tab (received time, sender domain, reason) so nothing vanishes silently.
Attachment-level refusals do **not** refuse the message (decision): the item is created with `refusedAttachments[]` so the workflow (AP exception
path) and a human see that a supplier sent, for example, an `.exe` or a 40 MiB scan. Refusing the whole message would hide the invoice body and the
other, valid attachments; partial acceptance is safe because nothing refused is stored.

### 5.6 Dispatcher: queue item or run (Platform API)

- `IntakeDispatcher` (hosted service, SQL lease `platformapi:intake-dispatcher`, like the trigger scheduler) picks `Stored` rows (`UPDLOCK, READPAST`).
  Acts as the registered service account **`email-intake`** (new row in `tenancy.ServiceAccounts`) through `CallerPrincipal.ForService` for the message's
  tenant, derived from the row, never from input. Checks `IPrincipalPermissionChecker` each dispatch (revoking the permission stops intake at once).
- Queue target: permission `svc.queues.add-for-intake`; in **one transaction**: insert the queue item with `Reference = 'email:' + MessageId` (filtered
  unique index `(QueueId, Reference)` makes a retry a no-op returning the existing item) and `UPDATE intake.Messages SET State='Delivered',
  QueueItemId=...  WHERE State='Stored'`. The dispatcher calls a new internal writer method that takes the service principal (the user-path
  `queues.manage` check stays for users).
- Workflow target: permission `svc.runs.start-for-intake`; the same idempotency-key reservation store as `InProcessWorkflowRunTrigger` with key
  `email:<MessageId>`; run row records `IntakeMessageId` and no `StartedByUserId`; then `Delivered` with `RunId`. A crash after the run started and
  before `Delivered` finds the completed reservation and only finishes the bookkeeping.
- Verifier before either: intake exists, `Running`, same tenant; target queue or workflow in the **intake's project** (re-read, not trusted from the
  row); workflow has a promoted version. Failures: `Failed` with reason (`TARGET_GONE`, `TARGET_PROJECT_MISMATCH`, `PERMISSION_REVOKED`), audited,
  intake paused.
- The Runner makes no Platform API call in this design (no new `/internal/v1` route). The outbox keeps the state change and the item creation
  atomic in the platform database.
- Fairness (review cycle 2, EI-R11): the outbox is listed round-robin by tenant; a tenant at its run quota has all of its workflow-bound Stored
  messages deferred in one update for the wait; the capacity check runs before any audit record (EI-R13). A run row the start left undispatched is
  claimed and dispatched by the run starter before the message is marked Delivered (EI-R12).

### 5.7 Graph adapter (same port)

`IMailboxClient` = `ListNewAsync(cursor, max)`, `GetSizeAsync`, `FetchRawAsync(id, maxBytes)`, `MarkAsync(id, kind)`, `ListFoldersAsync`. Graph:
`/users/{mailboxAddress}/mailFolders/{id}/messages` with `Prefer: IdType="ImmutableId"`, raw MIME by `/messages/{id}/$value` (so both protocols use
the same MIME pipeline), mark by a `singleValueExtendedProperty` or category `Swyft-Processed` plus optional move. Identity key `(IntakeId,
UidValidity = 0, ProviderMessageId)` (separate nullable column, unique). Engine `HttpClient` with the connect callback and `CredentialBoundHost`,
redirects off, decompression off, 30 s per request, honours `Retry-After` up to 120 s. **Tested only against a loopback stub; no live Microsoft 365
tenant test exists in this chunk.**

## 6. Controls

| Id | Control | Where | Test(s) |
|---|---|---|---|
| EI-C01 | Mailbox form declares no secret field; no `security=none` option; user name only in vault material | `MailboxConnectionTypeRegistration` | `EngineDescriptorContractTests.FormSchemasDeclareNoSecretFields` (extended to `mailbox`); `MailboxConnectionTypeTests.NoPlaintextSecurityOption` (AgentCatalog.Tests) |
| EI-C02 | Vault material shape exact per protocol, else `SECRET_SHAPE_INVALID`, material cleared after use | `MailboxCredentialSource` (Runner) | `MailboxCredentialSourceTests.SecretShape_Refusals` (extra, missing, `value`, connection string) (AgentRunner.Tests) |
| EI-C03 | Mailbox Test/Discover is a Runner job with ids only; Platform API never connects | `ConnectionService`, `MailboxTestWorker` | [DB] `MailboxTestJobTests.RowCarriesIdsOnly`, `PlatformApiArchitectureTests.NoMailLibraryOrMailEgress` (PlatformApi.Tests) |
| EI-C04 | Intake start requires the connection Active (second-person approved); re-checked every cycle; superseded/archived -> paused `CONNECTION_NOT_ACTIVE` | `IntakeService.StartAsync`, `EmailIntakeCycleService` | [DB] `IntakeLifecycleTests.Start_DraftConnection_Refused`, `.Cycle_ConnectionArchived_PausesAndSendsNothing` (EmailIntake.Tests) |
| EI-C05 | Broker intake lease: rows read by the Broker, Active revision, purpose `MailboxIntake`, unbound scope refused, one open lease per cycle, TTL <= 10 min, single denial | `ProbeCredentialBrokerService`, migration 0059 | `BrokerIntakeLeaseTests.ListedHost_Granted`, `.UnboundScope_Denied`, `.UnlistedHost_Denied`, `.ForeignOrStaleCycle_DeniedIdentically`, `.OneOpenLeasePerCycle`, `.TtlClamped`, `.BothIdsOrNeither_400` (CredentialBroker.Tests) |
| EI-C06 | Runner host decision before the lease; bound host asserted at connect; DNS resolved once and every address classified; socket connected by validated IP | `MailboxConnector` (MailKit adapter) | [IMAP] `MailboxHostBindingTests.UnlistedServer_NoLeaseNoConnect`, `MailboxConnectorTests.PrivateAddress_Refused`, `.RebindingName_UsesValidatedIpOnly` (EmailIntake.Tests) |
| EI-C07 | Operator lists `EmailIntake:AllowedServers`/`AllowedPorts` both required with the scope list | `MailboxTargetPolicy` | `MailboxTargetPolicyTests.OffOperatorList_Refused`, `.PortNotAllowed_Refused` |
| EI-C08 | TLS mandatory: implicit or STARTTLS-required, TLS 1.2+, chain and name validated, revocation checked; the only exception is a Development pin: `EmailIntake:Development:PinnedSpkiSha256` (SHA-256 of the leaf's SubjectPublicKeyInfo) honoured only when `IHostEnvironment.EnvironmentName == "Development"` exactly **and** the host is loopback; the options validator stops the host at start if the setting exists in any other environment | `MailboxTlsPolicy`, `EmailIntakeOptionsValidator` | [IMAP] `MailboxTlsTests.SelfSignedWithoutPin_Refused`, `.PinMatches_Development_Loopback_Allowed`, `.PinIgnored_NonLoopback`, `.WrongPin_Refused`, `.StartTlsNotOffered_Refused` (server without STARTTLS); `EmailIntakeOptionsValidatorTests.PinOutsideDevelopment_HostFails` |
| EI-C09 | No plaintext authentication ever (Development included): port 143 only with STARTTLS completed before `AUTHENTICATE`/`LOGIN` | `MailboxConnector` | [IMAP] `MailboxTlsTests.PlaintextPort_NeverSendsCredential` (plain listener records bytes; asserts no `LOGIN`/`AUTHENTICATE`) |
| EI-C10 | NTLM, GSSAPI, Kerberos, ANONYMOUS removed before authenticate | `MailboxConnector` | `MailboxConnectorTests.AmbientIdentityMechanismsRemoved` (fake capability list) |
| EI-C11 | MailKit protocol logging never on; adapter exceptions mapped to codes, logged by type and code only, never `Message` (server text may echo the user name) | MailKit adapter | `MailKitArchitectureTests.ProtocolLoggerNeverReferenced` (reflection over the adapter assembly), `MailboxErrorMapperTests.NoServerTextInCodes` |
| EI-C12 | Marker credential in no sink | Runner, Broker, adapter | [IMAP][DB] `IntakeSecretSinkTests.MarkerPasswordNowhere` (NLog memory target all levels, audit rows, `intake.*` rows, `dt.History`, `dt.Payloads`, exception text, queue item, artifacts) |
| EI-C13 | Revoke after every cycle on every path (success, failure, cancel, lease loss) | `EmailIntakeCycleService` | [IMAP][DB] `IntakeCycleTests.LeaseRevoked_OnSuccessFailureCancelAndLeaseLoss` |
| EI-C14 | Required delivery audit before the credential is used; failed write -> nothing sent, lease revoked | `MailboxCredentialSource` | `MailboxCredentialSourceTests.AuditWriteFails_NothingSentAndRevoked` |
| EI-C15 | Folder name validated (<= 255, no control/bidi, no `*` or `%`), from Discover list or typed; no folder creation | `IntakeRules` | `IntakeRulesTests.FolderNameRefusals` |
| EI-C16 | No HTML rendering: `text/plain` part preferred; HTML-only messages reduced by MimeKit `HtmlToText` with script/style content dropped, `href`/`src` values discarded (visible text kept), no CSS, no image, no fetch; no HTTP client in the MailKit adapter | `MailBodyExtractor` | `MailBodyExtractorTests.HtmlOnly_ScriptStyleAndUrlsDropped`, `.TextPartPreferred`, `.TrackingPixel_NeverFetched` ([HTTP] stub counts zero requests); `MailKitArchitectureTests.NoHttpClientInAdapter` |
| EI-C17 | No link following anywhere in intake; URLs in text stay inert text; Console renders email fields as text, no linkify | intake, Console | vitest `QueueItemEmailView.rendersAsTextNoAnchors`, `RefusedMessages.rendersAsText` |
| EI-C18 | MIME caps: depth <= 8 (`ParserOptions.MaxMimeDepth` or a counting walk), parts <= 100, headers <= 500 and <= 256 KiB, single header <= 16 KiB; exceeding -> message refused | `MimeLimits` (adapter) | `MimeLimitsTests.DeepNesting_Refused` (1,000 levels, no stack overflow), `.ThousandParts_Refused`, `.HugeHeader_Refused`, `.MimeBomb_BoundedMemory` |
| EI-C19 | Header and text sanitising: decoded encoded-words, unknown charsets replaced not thrown, NFC, C0/C1 controls (except `\n`, `\t` in body), bidi overrides and isolates (U+202A-202E, U+2066-2069), zero-width (U+200B-200D, U+2060, U+FEFF) removed; CR/LF removed from header values; subject cut to 500, body text cut to 32,000 characters (`bodyTruncated:true`), raw text part read <= 1 MiB | `MailTextSanitizer` (Domain) | `MailTextSanitizerTests.Theory` (bidi, zero-width, encoded-word with CRLF, 8bit garbage, overlong), `MailBodyExtractorTests.BodyCapped` |
| EI-C20 | Filters (from, subject contains, has attachment) are convenience only, documented as not authentication; never used to grant anything | `IntakeFilter`, help page | `IntakeFilterTests.Semantics`; help page text reviewed |
| EI-C21 | Payload marked `untrusted:true` (as `ReadDocumentRuntime`) with a fixed `source:"email"`; sender authentication taken only from the **first** `Authentication-Results` header whose authserv-id equals `EmailIntake:TrustedAuthServId` (else `unknown`); recorded as data `senderAuthentication`, never a decision | `IntakePayloadBuilder` | `IntakePayloadBuilderTests.UntrustedFlagAlwaysPresent`, `.ForgedAuthResultsBelowTrustedOne_Ignored`, `.SchemaFixed` |
| EI-C22 | Attachment allow-list: sniffed kind AND extension AND declared type agree; defaults PDF, PNG, JPEG, TIFF, CSV, XLSX; `application/octet-stream` counts as undeclared, any other contradicting type -> `TYPE_MISMATCH`; stored content type is the canonical sniffed type, never the declared one | `AttachmentClassifier` (Domain) | `AttachmentClassifierTests.Matrix` (exe renamed .pdf, PDF named .png, PDF with `image/png`, octet-stream PDF accepted, polyglot PDF/ZIP refused) |
| EI-C23 | Magic bytes: PDF `%PDF-` within the first 1,024 bytes; PNG 8-byte signature; JPEG `FF D8 FF`; TIFF `II*\0`/`MM\0*`; XLSX = ZIP local header plus EI-C24; CSV = no known magic, valid UTF-8 (BOM allowed), no NUL in the first 64 KiB | `AttachmentClassifier` | `AttachmentClassifierTests.MagicBytes` |
| EI-C24 | XLSX inspected by central directory only, nothing decompressed: <= 1,000 entries, sum of declared sizes <= 50 MiB, per-entry ratio <= 100, no encrypted entry, no `..`/absolute/backslash entry name, `[Content_Types].xml` and `xl/workbook.xml` present, `xl/vbaProject.bin` refused (`MACRO_WORKBOOK`); any read error -> refused | `XlsxInspector` (BCL `ZipArchive`) | `XlsxInspectorTests.ZipBomb_RefusedWithoutInflating` (42.zip style), `.MacroWorkbook_Refused`, `.TraversalEntry_Refused`, `.EncryptedEntry_Refused`, `.ValidWorkbook_Accepted` |
| EI-C25 | Caps: per attachment <= 15 MiB (under the 16 MiB artifact cap), <= 20 accepted attachments per message, message total by EI-C18/5.5; over-cap attachment refused `ATTACHMENT_TOO_LARGE`/`TOO_MANY_ATTACHMENTS` | `AttachmentPolicy` | [IMAP] `AttachmentIntakeTests.Oversize_Refused_MessageStillProcessed`, `.TwentyFirst_Refused` |
| EI-C26 | Filename sanitising: RFC 2231 decoded, path parts stripped (`/`, `\`), EI-C19 character rules, `<>:"\|?*` replaced, trailing dots/spaces removed, Windows reserved names (CON, PRN, AUX, NUL, COM1-9, LPT1-9, any extension) prefixed `_`, <= 120 chars keeping the extension, empty -> `attachment-<n>.<ext>`; display only, never a storage key | `AttachmentFileName` (Domain) | `AttachmentFileNameTests.Theory` (`../../etc/passwd.pdf`, `CON.pdf`, `invoice‮fdp.exe`, 300-char name) |
| EI-C27 | Attachments stored in the artifact store with tenant and project, plaintext SHA-256 recorded in `intake.MessageAttachments`; readable only by the run started for, or processing, that message (Q1 design) | `IntakeArtifactWriter`, artifact reader rule | [DB] `IntakeArtifactTests.StoredWithTenantProjectAndHash`, `.OtherRunSameTenant_CannotRead`, `.OtherProject_CannotRead` |
| EI-C28 | Calendar (`text/calendar`), TNEF (`application/ms-tnef`, `winmail.dat`), embedded `message/rfc822` and signatures/encrypted parts are not processed: recorded as refused attachments (`CALENDAR_IGNORED`, `TNEF_NOT_SUPPORTED`, `EMBEDDED_MESSAGE`, `SMIME_NOT_SUPPORTED`) | `MailPartWalker` | `MailPartWalkerTests.SpecialPartsRefusedNotRecursed` |
| EI-C29 | Identity `(IntakeId, UidValidity, Uid)` unique (Graph: `(IntakeId, ProviderMessageId)`); insert-first claim; `ClaimToken` fencing on every transition | `intake.Messages` (0059), `SqlIntakeMessageStore` | [DB] `IntakeMessageStoreTests.DuplicateClaim_SecondLoses`, `.StaleTokenTransition_RowcountZero` |
| EI-C30 | `Stored` commit atomic with attachments rows and watermark; lease re-checked inside the transaction; audit written before commit | `EmailIntakeCycleService` | [DB] `IntakeCycleTests.CrashBeforeCommit_ReprocessedOnce`, `.LeaseLostBeforeCommit_NothingCommitted` |
| EI-C31 | Secondary identity by raw `ContentSha256` only; Message-ID is recorded (SHA-256) for correlation and flags `possibleDuplicate:true`, never drops a message | `IntakeDeduplicator` | [DB] `IntakeDeduplicatorTests.SameContent_Skipped`, `.SameMessageIdDifferentContent_ProcessedAndFlagged` |
| EI-C32 | Server mark after commit, idempotent (keyword, then optional move; missing UID = done); `BODY.PEEK` so `\Seen` is untouched | MailKit adapter | [IMAP] `ServerMarkTests.MarkRepeated_NoError`, `.MoveThenRetry_NoDuplicate`, `.SeenFlagUnchanged` |
| EI-C33 | UIDVALIDITY change: audited `intake.uidvalidity-changed`, watermark reset, messages with `$SwyftProcessed`/`$SwyftRefused` skipped by search, others deduplicated by content hash; Keyword mode requires `KEYWORDS_SUPPORTED` at start (else Move mode is required) | `EmailIntakeCycleService` | [IMAP] `UidValidityTests.Reset_NoDuplicateItems` (GreenMail folder recreated with the same messages) |
| EI-C34 | Lease per intake `runner:email-intake:<intakeId>` via `IDistributedLeaseFactory`; `IsStillHeldAsync` before each commit and each mark; lost -> stop the cycle, revoke, leave `Claimed` rows for takeover after 5 min | `EmailIntakeWorker` | [IMAP][DB] `ExactlyOnceTests.TwoRunners_OneItemPerMessage` (two workers, 30 messages), `.KillMidCycle_RestartCreatesNoDuplicate`, `.LeaseLossMidCycle_NoDuplicate` |
| EI-C35 | Poison: `Attempts > 3` -> `Refused` reason `POISON`, marked `$SwyftRefused`, audited, listed in the Console; a message never blocks later messages | `EmailIntakeCycleService` | [IMAP] `PoisonMessageTests.ParserCrashMessage_SkippedAfterThreeAttempts_OthersFlow` |
| EI-C36 | Dispatcher exactly-once: queue item `Reference = email:<MessageId>` in the same transaction as `Delivered`; run start through the idempotency reservation `email:<MessageId>` | `IntakeDispatcher` | [DB] `IntakeDispatcherTests.CrashAfterInsert_RetryReturnsSameItem`, `.CrashAfterRunStart_NoSecondRun`, `.TwoDispatchers_OneItem` |
| EI-C37 | Intake is project-scoped; every route goes through `IProjectAccessPolicy`; unreachable project or foreign intake = same 404; tenant only from the principal | `IntakesController`, `IntakeService` | [DB] `IntakeHttpTests.ForeignTenant_404`, `.NonMemberProject_404`, `.ClientTenantIgnored`, `.ServicePrincipal_Refused`; route-enumeration test |
| EI-C38 | Target queue or workflow in the same tenant and the intake's project (tenant-shared queues with NULL project refused); re-verified by the dispatcher on every message | `IntakeService`, `IntakeDispatcher` | [DB] `IntakeHttpTests.QueueOtherProject_Refused`, `.SharedQueue_Refused`, `IntakeDispatcherTests.TargetMovedProject_FailsAndPauses` |
| EI-C39 | Permissions: new `intake.manage` (create, edit, delete, start, stop; seeded to Admin only, tenant-level); creator must also hold `queues.manage` (queue target) or `runs.start` (workflow target) in that project, re-checked at start; view needs `workflows.view` in the project; dispatcher's account `email-intake` holds only `svc.queues.add-for-intake` and `svc.runs.start-for-intake`; users never get `svc.*`, the account never a persona. **Condition on delegation (review cycle 1):** the creator's target permission is checked through the caller's TENANT-level personas (`IPrincipalPermissionChecker`), which is sufficient only while `intake.manage` is Admin-only (an Admin reaches every project). Before `intake.manage` is ever granted to a non-Admin persona, the target permission must be checked in the intake's project (project-scoped personas) and the route policy re-reviewed | migration 0059, `IntakeService`, `IntakeDispatcher` | [DB] `IntakeHttpTests.PersonaMatrix`, `.CreatorWithoutRunsStart_Refused`, `IntakeDispatcherTests.PermissionRevoked_StopsAtNextMessage`, `ServicePermissionSeedTests.EmailIntakeAccountHasOnlyItsCodes`, `IntakeRunStarterTests.RealIntakeServicePermission_FollowsTheDatabase` |
| EI-C40 | Console: email text rendered as plain text (no `dangerouslySetInnerHTML`, no `href`/`src` from mail data); attachments downloaded only as `Content-Disposition: attachment` with `X-Content-Type-Options: nosniff` | Console, artifact download route | vitest `QueueItemEmailView.noHtmlSinks`; [DB] `ArtifactDownloadTests.IntakeArtifact_AttachmentDispositionNosniff` |
| EI-C41 | Per-tenant limits: `EmailIntake:TenantMessagesPerMinute` (default 120), `TenantBytesPerHour` (default 500 MiB), per intake `MaxMessagesPerCycle` 50; over the limit the rest stay on the server unclaimed (no loss), one coalesced `intake.rate-limited` audit per window | `IntakeRateLimiter` (SQL counters) | [DB] `IntakeRateLimitTests.OverTenantLimit_LeavesMessagesOnServer`, `.LimitShared_AcrossIntakesOfTenant`, `.CoalescedAudit` |
| EI-C42 | Poll interval floor 60 s (default 120 s), enforced at save and in the worker; Graph `Retry-After` honoured; intake cycle leases have their own Broker cap (`IntakeCycleMaxPerTenantPerHour`, default 360), separate from the probe cap (wizard tests, relational and mailbox jobs) and the tenant lease quota (EI-R06) | `IntakeRules`, worker, Broker | `IntakeRulesTests.PollIntervalBelowFloor_Refused`, `EmailIntakeWorkerTests.NeverPollsFasterThanFloor`, `BrokerIntakeProbeCapTests.IntakeCap_SeparateFromProbeCap` |
| EI-C43 | Audit through `IAuditWriter` for every event in section 7, granted and denied; sender recorded as **domain only** (A-label) plus `messageId`; never address, display name, subject, body, filename, secret, token, vault path or key id | event-type providers (Runner, Platform API) | [IMAP][DB] `IntakeAuditTests.EveryEventWritten`, `.NoPersonalDataOrSecret` (scans every column for the marker address, subject, filename, password) |
| EI-C44 | NLog only; at every level: ids, counts, codes, sender domain; never full address, subject, body, filename, folder name, credential | all intake code | `IntakeLogTests.MemoryTarget_NoAddressSubjectBodyFilename` (all levels on); `ArchitectureTests.NoConsoleWriteLine` (existing) |
| EI-C45 | Graph least privilege: application permission `Mail.ReadWrite` restricted to the one mailbox (Exchange RBAC for Applications or an application access policy, operator-documented); token through the Broker (Q7); only `graph.microsoft.com`/`login.microsoftonline.com` on the scope list; stub-tested only | `GraphMailboxClient`, `docs/secrets.md` note | [HTTP] `GraphMailboxClientTests.UsesOnlyMailboxPath`, `.RedirectRefused`, `.RetryAfterCapped`, `.SameMimePipeline` |
| EI-C46 | MailKit/MimeKit (MIT) only in `AgentPlatform.EmailIntake.MailKit`, exact version pinned (no range), no transitive use elsewhere | csproj, architecture test | `MailKitArchitectureTests.OnlyAdapterReferencesMailKit` (scans every csproj and loaded assembly references) |
| EI-C47 | Parser resource bounds: parse in the Runner under a per-message 30 s deadline and a counting stream; parsing never runs on the Platform API | MailKit adapter | `MimeLimitsTests.SlowParse_DeadlineRefuses`, `.LongLineLiteral_Bounded` |
| EI-C48 | Personal data retention: `intake.Messages.SenderAddress` nulled after `EmailIntake:SenderRetentionDays` (default 30); rows deletable (not append-only); payload lives in the queue item/run under their retention | `IntakeHousekeeping` | [DB] `IntakeHousekeepingTests.SenderAddressPurged` |
| EI-C49 | Test against the local IMAP server: exactly-once across restarts, allow-list, oversize refusal, credentials not logged, tenant isolation (DoD) | suites above | [IMAP] `EmailIntakeEndToEndTests.DemoLabStyleInvoices_OneItemEach` plus EI-C12, C25, C34, C37 |

## 7. Audit actions (all through `IAuditWriter`; categories registered by each host's `IAuditEventTypeProvider`)

| Action | Host | Category | Outcome / required | Attributes (allow-listed) |
|---|---|---|---|---|
| `connectors.test.requested` (kind `MailboxTest` or `MailboxDiscover`) | Platform API | connectors | existing, required Granted first; Denied with `KIND_INVALID` / `NOT_FOUND` | as the wizard model (`connectionId`, `revisionId`, `testId` = the job id, `kind`, `revisionState`) |
| `connectors.mailbox-details.saved` (review cycle 1, EI-R04) | Platform API | connectors | required Granted before the write; Denied with the validation code or `NOT_FOUND`; Error when the Draft vanished in between | `connectionId`, `revisionId`, `protocol`, `host` (server:port) |
| `broker.probe.granted` / `.denied` | Broker | credentials | required grant; deny reasons incl. `HostNotAllowed` | + `intakeCycleId` |
| `runner.mailbox.credential-delivered` | Runner | credentials | required before use; Error with `LeaseDenied`, `SecretShapeInvalid`, `HostNotListed`, `ListUnavailable` | `connectionId`, `intakeId`, `intakeCycleId`, `purpose`, `hostPolicy`, `host` |
| `intake.created` / `.updated` / `.deleted` | Platform API | intake | Granted first (required), Denied with code | `intakeId`, `projectId`, `connectionId`, `targetKind`, `targetId` |
| `intake.started` / `.stopped` / `.paused` | Platform API / Runner | intake | Granted / Denied; paused is system with reason | `intakeId`, `reason` |
| `intake.message.accepted` | Runner | intake | required before commit | `intakeId`, `messageId`, `senderDomain`, `attachmentsAccepted`, `attachmentsRefused`, `bytes`, `contentSha256` (digest kind) |
| `intake.message.refused` | Runner | intake | Denied | `intakeId`, `messageId`, `senderDomain`, `reason` |
| `intake.attachment.refused` | Runner | intake | Denied, at most 20 per message then one summary | `messageId`, `reason`, `extension` (<= 10 chars, sanitised), `sniffedKind`, `sizeBytes` |
| `intake.message.delivery-attempted` | Platform API | intake | Granted, REQUIRED and written BEFORE the delivery, naming the item or run id it creates (review cycle 2, EI-R13; replaces the cycle-1 "delivered before delivery" record); never written while the tenant waits at its run quota (the capacity check comes first) | `intakeId`, `messageId`, `queueItemId` or `runId` |
| `intake.message.delivered` | Platform API | intake | Granted only AFTER the message really moved to Delivered (EI-R13), naming the item or run; Error with the code when a delivery fails or hits the quota after the attempt record, or the message is refused | `intakeId`, `messageId`, `queueItemId` or `runId` |
| `intake.uidvalidity-changed`, `intake.rate-limited` | Runner | intake | Warning-level Granted, coalesced per window | `intakeId`, counts |
| `intake.cycle.completed` | Runner | intake | Granted / Error | `intakeId`, `intakeCycleId`, counts, `resultCode` |

Sender as domain, not a hash: the chain is append-only and cannot be erased (docs/audit.md section 4); an unsalted address hash is reversible by
dictionary and so is still personal data, and a keyed hash needs a key outside the chain. The domain identifies the supplier organisation, which is
what an investigation needs; the `messageId` joins to `intake.Messages`, whose `SenderAddress` is erasable (EI-C48).

## 8. Failure modes

| Failure | Behaviour | Control |
|---|---|---|
| Broker down / denies | cycle ends `LEASE_UNAVAILABLE`, nothing connects, retried next interval; three consecutive -> intake paused, audited | EI-C05, C13 |
| Certificate invalid / revocation unknown | refused `TLS_FAILED`, no credential sent, intake paused after 3 | EI-C08 |
| Runner crash between claim and commit | row stays `Claimed`; taken over after 5 min with a new token; artifacts of the lost attempt are unreferenced and expire (intake artifacts unreferenced after 24 h are purged) | EI-C29, C30 |
| Crash after commit, before server mark | next cycle: unique key -> row `Stored` -> mark only | EI-C32 |
| Crash after queue insert / run start, before `Delivered` | `Reference` returns the existing item; the run is found by `IntakeMessageId` (unique index), the reservation is never released once the run row exists | EI-C36 |
| Dispatch error of one message (DB, DTF, orphaned reservation) | that message stays `Stored` with a backoff (30 s doubling, max 15 min); the pass moves on | EI-C36 (EI-R02) |
| Tenant at its run quota | its messages wait (60 s, no attempt counted); other tenants are still delivered | EI-C36 (EI-R02) |
| Lease lost mid-cycle | stop before next commit or mark; revoke | EI-C34 |
| Two Runners hold the lease (clock skew) | unique key and `ClaimToken` fencing serialise; commits and settles of one intake take the intake's lock first (no deadlock, so no retry and no orphan attachment); one item per message | EI-C29, C34 |
| UIDVALIDITY reset | keyword search plus content hash; audited | EI-C33 |
| Artifact quota exceeded | claim released (not poison), intake paused `ARTIFACT_QUOTA`, audited | EI-C27 |
| Target queue/workflow deleted or moved | message `Failed` `TARGET_GONE`, intake paused | EI-C38 |
| Mail flood | per-cycle and per-tenant caps; backlog stays on the server | EI-C41, C42 |
| Hostile server: endless literal, slow drip | counting stream caps and 30 s deadlines; connection dropped | EI-C18, C47 |
| Audit store down | required events fail -> nothing committed or delivered | EI-C14, C30 |

## 9. Owner questions (spec level)

- **Q1 (blocking for the queue path). Artifact ownership.** `artifacts.Artifacts.RunId` is `NOT NULL` with an FK to `execution.RunHistory`, and
  `read_document` reads only artifacts of the same run (`ReadDocumentRuntime`, line 156). An intake message has no run when it becomes a queue item.
  Proposal: `RunId` becomes NULL-able with a new `IntakeMessageId` column (CHECK exactly one); tenant quotas still apply; read rule: a run may read an
  intake artifact when (a) the run's own `execution.RunHistory.IntakeMessageId` (written when the run row is created, before the orchestration is
  scheduled) equals the artifact's, for the workflow target, or (b) an `intake.MessageArtifactGrants (MessageId, RunId)` row exists, written by the
  queue consumer when a run claims the item whose `Reference` is `email:<MessageId>`, for the queue target. Same tenant and project always required.
  This changes a run-scoped component's model, so it needs the owner's agreement. Writing artifacts after the dispatcher has started the run is not
  an acceptable workaround (the workflow may read before its inputs exist), so both target paths wait for Q1.
- **Q2. Demo lab mail server is plaintext.** smtp4dev in `docker-compose.demo-lab.yml` exposes IMAP on 143 without TLS. EI-C09 forbids plaintext
  authentication even in Development. The lab needs IMAPS (GreenMail, or smtp4dev's IMAP TLS option if it has one: unverified) with its certificate
  pinned per EI-C08. This touches `build-ap-demo-lab` files.
- **Q3. Who may create intakes.** Connections are tenant-level (wizard Q2), so a project-level permission would let a project member pipe any tenant
  mailbox into their project. This model seeds `intake.manage` to Admin only. Delegating to Project Owners needs connection-to-project grants first.
- **Q4. "Untrusted" is a label, not an enforcement.** The payload carries `untrusted:true`, as `read_document` does, but nothing in the harness yet
  treats such content differently (it is not wrapped, delimited or kept out of system prompts). Prompt injection in an invoice email is therefore
  mitigated by tool least privilege, agent contracts and human approval of payments, not by the flag. Recommend a follow-up harness chunk that wraps
  untrusted fields as delimited data in tool results.
- **Q5. TNEF and attached `.eml` are refused.** Outlook senders using rich text put attachments inside `winmail.dat`; those invoices arrive as
  refused attachments. Owner to accept, or to schedule a TNEF reader later.
- **Q6. Sender authenticity.** `From` is spoofable; the intake records the receiving server's DMARC/SPF/DKIM verdict as data only. Should an intake
  option "require DMARC pass" (refuse otherwise) exist? Default off in this model.
- **Q7. Graph client secret.** Delivering `clientSecret` to the Runner lets it mint tokens for the app's full grant until the lease ends. Preferred:
  the Broker performs the client-credentials exchange and returns only the access token (lifetime <= 60 min, scope `.default`), so the secret never
  leaves the Broker; certificate credentials preferred over secrets. This is a new Broker capability; if not built now, Graph ships stub-tested with
  secret delivery and this risk recorded.

### Decisions recorded at build (2026-11-19)

Each answer below is an **Architect decision, pending owner**. It stands unless the owner overrides it.

- **Q1:** built as proposed. Migration 0059 makes `artifacts.Artifacts.RunId` nullable and adds `IntakeMessageId`, with a CHECK that exactly one of the two is set. A run started from a message carries `execution.RunHistory.IntakeMessageId`. Access works as follows:
  - `ReadDocumentRuntime` lets a run read an intake artifact when that run was started for the message, or holds a grant row in `intake.MessageArtifactGrants`. The run and the artifact must also share a tenant and a project.
  - The grant store exists (`IMessageArtifactGrantStore`), but nothing calls it yet, because no queue consumer exists.
- **Q2:** the tests use their own GreenMail with IMAPS on 127.0.0.1:6894. `scripts/email-test-server.ps1` runs it on 6893 for local use. The demo lab files were not changed. **Follow-up:** the demo lab needs IMAPS (smtp4dev serves plaintext IMAP on 143).
- **Q3:** `intake.manage` is Admin only, as proposed.
- **Q4:** a follow-up harness chunk will wrap untrusted fields.
- **Q5:** TNEF and attached `.eml` files are refused, as proposed.
- **Q6:** there is no DMARC requirement for now. Recorded as a follow-up.
- **Q7:** the Graph client sits behind the same `IMailboxClient` seam:
  - It is built on a hand-written `HttpClient` and only tested against a stub.
  - It is **off by default** (`EmailIntake:Graph:Enabled=false`).
  - No Broker token-exchange capability was built. When Graph is enabled, the Broker lease delivers the client secret to the Runner. That is residual risk R-E10 below.
  - **It has never been tested against a real Microsoft 365 tenant.**

## 10. Residual risks

- R-E10 (Q7): when Graph is enabled, the app's client secret reaches the Runner for the lease lifetime, and a compromised Runner could mint tokens for the app's whole grant during that time. Graph is off by default. A Broker-side token exchange is the follow-up.

- R-E1: a listed, approved mail server can itself be malicious (it returns crafted content); bounded by parser caps and the allow-list.
- R-E2: spoofed senders reach the workflow; `senderAuthentication` is data; AP payments must be approval-gated downstream.
- R-E3: prompt injection relies on downstream controls until Q4 is built.
- R-E4: XLSX inspection trusts declared central-directory sizes; any later reader (files engine) must stream with its own caps.
- R-E5: CSV formula injection (`=`, `+`, `-`, `@` cells) is stored as received; any export to a spreadsheet must neutralise it.
- R-E6: .NET strings holding the password cannot be wiped; lifetime limited to one cycle scope.
- R-E7: the sender domain in the audit chain can identify a person when a vanity domain is used.
- R-E8: a compromised Runner can request an intake lease for any running intake of its token's tenant (CC-F15 class).
- R-E9: Graph is not tested against a live Microsoft 365 tenant in this chunk.

## 11. Sign-off conditions

The Security Engineer signs off when EI-C01..EI-C49 have their named tests present and passing on `AgentPlatformEmail` (the [IMAP] tests against
GreenMail in Docker, or explicitly reported as not run with the reason), the inherited W5, W8, W14, W21, W29-W31 and CC-22..CC-27 tests still pass,
the full AgentRunner suite and the EmailIntake, CredentialBroker, CredentialHosts, AgentCatalog, WebApiGateway, PlatformApi, Audit and Console suites
pass, and Q1-Q7 are recorded in the ledger with the owner's answer or as open (Q1 answered before the queue or workflow target ships).

## 12. Post-completion review (2026-11-20, branch head b99fe36c)

**Verdict: blocking findings.** Code read against EI-C01..EI-C49; EmailIntake suite 117/117 passed ([IMAP] tests ran against GreenMail on 6894, none
skipped), CredentialBroker `BrokerIntake*` 8/8, Runner mailbox unit tests 18/18 (filtered; the full AgentRunner suite was not run by this review),
Console email tests 45/45.

Must fix before approval:

- **EI-R01 (Blocking, EI-C06 not implemented for mailbox leases).** The Broker binds the approved destination only for relational jobs
  (`ProbeCredentialBrokerService`, `AssociateApprovedDestination` guarded by `RelationalJobId`). For a mailbox Test/Discover job the Runner skips its own
  host decision (`MailboxCredentialSource`, `hostPolicy = "BrokerDecided"`) and connects to the server it read when it claimed the job
  (`SqlMailboxJobStore.ClaimNextAsync`), while the Broker decides on the Draft details it reads later (`EfProbeIntakeReader.FindMailboxJobAsync`). Draft
  details stay editable (`PUT .../draft/mailbox-details`, trigger allows Draft). One Admin alternating the server between a host on
  `EmailIntake:AllowedServers` but not on the scope's allowed hosts and a listed host can win the race and send the scope's credential to the unlisted
  host, defeating the two-person allowed-hosts rule. Fix: bind the approved destination for `IntakeCycleId` and `MailboxJobId` leases, compare it with the
  target in `MailboxCredentialSource` before connect (mismatch: revoke, audit `ApprovedServerMismatch`, no connect), as `BrokerDatabaseLoginSource` does
  (WB-F01(b)); test both.
- **EI-R02 (High, availability across tenants).** `IntakeDispatcherService.DispatchOnceAsync` catches only `IntakeDispatchException`; the real run
  starter throws `RunQuotaExceededException`, an in-flight reservation `InvalidOperationException`, DTF failures. `ListStoredAsync` is global oldest-first,
  so one tenant at its run quota (a normal state) or one orphaned reservation stops delivery for every tenant on every pass. Fix: per-message handling,
  transient failures back off and the pass moves on; test with two tenants, one at quota.
- **EI-R03 (High, EI-C36 / EA3).** `InProcessIntakeRunStarter.StartAsync` releases the idempotency reservation on any exception, including after the run row
  was inserted or dispatched (DTF timeout, `CompleteAsync` failure); the message stays Stored and the next pass starts a second run for the same message. A
  crash between start and `CompleteAsync` leaves the reservation in flight forever. `CrashAfterRunStart_NoSecondRun` uses a fake starter. Fix: filtered
  unique index on `execution.RunHistory (IntakeMessageId)`, look the run up by message before starting, never release once the row exists; test the real
  starter with a failing `CompleteAsync`.

Follow-ups (not blocking): EI-R04 (Medium) no audit for the details PUT and for mailbox Test/Discover job requests (section 7 requires
`connectors.test.requested`); EI-R05 (Medium) with Graph enabled the client secret goes to `Graph:AuthorityUrl` and the token to `Graph:BaseUrl`, neither
host-decided (only `graph.microsoft.com` is); EI-R06 (Medium, spec) the Broker probe cap (60/h) counts intake leases, so two intakes at the default poll
exhaust a tenant's cap and block wizard tests; EI-R07 (Medium) test gaps: Broker `mailboxJobId` denials, third-person details save then approve, EI-C41
coalesced audit, EI-C17 refused-messages rendering; EI-R08 (Low) cancellation paths skip socket dispose and lease revoke (TTL is the backstop);
EI-R09 (Low) unreferenced intake artifacts live for the tenant retention, not 24 h; EI-R10 (Low) `Guid.Empty` as the RunId of intake artifacts is a
sentinel other readers could match.

### 12.1 Resolution (revision cycle 1, 2026-11-20, commit `db4ccfd9`)

Every finding above and the QA findings of the same review are fixed in `db4ccfd9` (migration `0059` re-applied idempotently; test database recreated).
The test classes named are in `tests/AgentPlatform.<Suite>.Tests`.

| Finding | Fix | Proof |
|---|---|---|
| EI-R01 (Blocking) | The Broker binds the approved destination (`AssociateApprovedDestination`) for intake cycle and mailbox job leases, not only relational jobs. `MailboxCredentialSource` compares the lease's approved server and port with the normalised host it will dial (cycle and job alike); a mismatch clears the material, revokes, audits `ApprovedServerMismatch` and returns `HOST_MISMATCH`, so nothing connects. Mailbox jobs snapshot the revision's details into `intake.MailboxJobs` (Protocol, ServerName, Port, SecurityMode, MailboxAddress; `CK_MailboxJobs_Snapshot`) when requested; the Runner's claim and the Broker's `EfProbeIntakeReader` both read the snapshot, and neither the Runner nor the Platform API may update it (column DENYs). A mailbox job of an archived connection is refused too. | AgentRunner `MailboxCredentialSourceTests.ApprovedServerMismatch_RevokedNoCredential` (cycle and job; other server, other port, none), `.MailboxJob_ApprovedEqualsSnapshot_Delivered`; CredentialBroker `BrokerIntakeLeaseTests.ListedHost_Granted` (approved destination in the lease), `.MailboxJob_Granted_ApprovedDestinationIsSnapshot`, `.MailboxJob_EditRace_BrokerDecidesOnSnapshot`; EmailIntake `MailboxTestJobTests.MailboxJobSnapshot_DetailsEditedAfterRequest_ClaimUsesSnapshot`; the end-to-end `MailboxWizardEndToEndTests` runs the real Broker and source with the check on |
| QA-B1 (Blocking) | `SqlIntakeDispatchStore.ListStoredAsync` joins `intake.Intakes` with `Status = Running` (and skips messages whose backoff has not passed). `IntakeCleanup` also fails the Stored rows (`TEST_CLEANUP`) of the tenants it stops; the test database was recreated. | EmailIntake `IntakeDispatcherTests.NonRunningBacklog_DoesNotStarveOthers` |
| EI-R02 (High) | `IntakeDispatcherService` handles each message on its own: a refusal still fails it and pauses the intake; any other exception leaves it `Stored` with `NextDispatchAt` (30 s doubling, max 15 min) and `DispatchAttempts` + 1 and the pass continues; the run quota (`RunQuotaExceededException` mapped to `IntakeDispatchWaitException` by the starter) defers it 60 s without counting and defers that tenant's other messages for the pass. | EmailIntake `IntakeDispatcherTests.TenantAtRunQuota_OtherTenantStillDelivered`, `.TransientFailure_MessageDeferred_PassContinues`, `.CrashAfterRunStart_NoSecondRun` |
| EI-R03 (High) | `UX_RunHistory_IntakeMessage` (UNIQUE, filtered) replaces the non-unique index. `InProcessIntakeRunStarter` looks the run up by message before anything else and after any start failure; it never releases the reservation once a run row exists (CompleteAsync failures are logged, the run returned); an in-flight reservation with no run row is released and retried. | PlatformApi `IntakeRunStarterTests.FailingComplete_ReturnsRun_RetryStartsNoSecondRun`, `.FailureAfterRunInsert_NoSecondRun`, `.FailureBeforeInsert_Released_RetryStartsOne`, `.OrphanedInFlightReservation_ReleasedThenOneRun`, `.SecondRunRowForMessage_RefusedByUniqueIndex` (all on the real host with the REAL starter) |
| QA-H1 (High) | `IntakeDispatcherHostedService.RunPassAsync` is one pass over a lease handle kept while `IsStillHeldAsync` proves it (released and re-acquired when lost). | EmailIntake `EmailIntakeWorkerTests.TwoWorkers_RealSqlLease_OneCycle`, `.LeaseSessionKilled_CycleStopsLeaseLost`; `IntakeDispatcherLeaseTests.TwoDispatchers_RealSqlLease_OnlyHolderDispatches`, `.LeaseSessionKilled_DispatchStopsAndOtherTakesOver` (real `SqlDistributedLeaseFactory`, KILL guarded by `DB_ID()`) |
| QA-H2 (High) | `PlatformIntakeCallerContext.CanAccessProjectAsync` requires the project to exist in the tenant (`IProjectReader`) and then `IProjectAccessPolicy.CanAccessProjectAsync`. | WebApiGateway `IntakeIsolationHttpTests.EveryRoute_ForeignTenantAndNonMember_SameAsMissing` (all twelve routes: foreign Admin with real ids and own Admin with random ids give one identical 404 body; a non-member gets that 404 on the three project-scoped reads and the route policy's 403 on writes, identically for real and random ids: `intake.manage` is Admin-only and an Admin reaches every project; the four connection routes are tenant-level by design; a member or the Admin gets 200/201/202/204), `.Create_ForeignTenantConnection_ConnectionInvalid`; `IntakeRoutePermissionTests.AdmittedPersonas_ReachTheController` now fails on any 5xx |
| QA-H3 (High) | (test gap) | EmailIntake `ExactlyOnceTests.CrashAfterCommitBeforeMark_RestartMarksOnceNoDuplicate`, `.CrashAfterCommitBeforeMark_MoveMode_RestartMovesOnce` |
| QA-H4 (High) | (test gap) | PlatformApi `IntakeRunStarterTests.RealIntakeServicePermission_FollowsTheDatabase` |
| EI-R04 (Medium) | `IntakeService.PutDraftDetailsAsync` writes `connectors.mailbox-details.saved` and `RequestJobAsync` writes `connectors.test.requested` (kind `MailboxTest` / `MailboxDiscover`, the job id as `testId`): Granted (required) before the write, Denied with the code on a refusal, Error if the row vanished in between. | EmailIntake `IntakeHttpTests.MailboxDetailsSave_AuditedBeforeWrite_DeniedOnRefusal`, `.MailboxJobRequest_AuditedBeforeInsert`; WebApiGateway `ConnectionWizardHttpTests.MailboxDetails_ThirdPersonSave_ThenRefusedAsApprover` (rows in `audit.AuditEvents`) |
| EI-R05 (Medium) | `EmailIntakeOptionsValidator` pins `Graph:BaseUrl` to `https://graph.microsoft.com` and `Graph:AuthorityUrl` to `https://login.microsoftonline.com` (https, port 443, no user info) outside Development. | EmailIntake `GraphOptionsValidatorTests.GraphHostsPinnedOutsideDevelopment` |
| EI-R06 (Medium) | `CredentialBrokerPolicyOptions.IntakeCycleMaxPerTenantPerHour` (default 360: twelve intakes at 120 s); intake cycle leases are counted only there (`CountIntakeCycleLeasesAsync`, deny reason `IntakeCapExceeded`); the probe cap and the tenant quota count connection tests, relational and mailbox jobs. | CredentialBroker `BrokerIntakeProbeCapTests.IntakeCap_SeparateFromProbeCap` (replaces the C42 test; both directions) |
| EI-R07 (Medium) | (test gaps) Also: the lost-race check after a failed lease record write now covers intake owners. EI-C17 (Console rendering) is not a backend item and is left to the UI test owner. | CredentialBroker `BrokerIntakeLeaseTests.MailboxJob_Refusals` (unknown, foreign, Pending, archived: one denial; Draft on an unbound scope refused); WebApiGateway `ConnectionWizardHttpTests.MailboxDetails_ThirdPersonSave_ThenRefusedAsApprover`; EmailIntake `IntakeRateLimitTests.CoalescedAudit` (real intake audit writer over the platform `AuditCoalescingWriter`) |
| EI-R08 (Low) | `ImapMailboxClientFactory.ConnectAsync` disposes the client and socket on every failure, cancellation included; `MailboxCredentialSource` disposes and revokes (own budget) on any failure after the lease, cancellation included. | AgentRunner `MailboxCredentialSourceTests.CancelledAfterLease_RevokedAnyway` |
| EI-R09 (Low) | Section 8 kept: `IntakeArtifactHousekeeping` (run hourly by the Runner's intake loop; only the Runner may update artifact rows) sets `ExpiresAt` to now on intake artifacts older than 24 h that no `intake.MessageAttachments` row references; the existing artifact purge then deletes them. | EmailIntake `IntakeArtifactHousekeepingTests.UnreferencedAfter24h_Expired_ReferencedKept`; orphan counts in `ExactlyOnceTests.KillMidCycle_RestartCreatesNoDuplicate` and `IntakeCycleTests.CrashBeforeCommit_ReprocessedOnce` |
| EI-R10 (Low) | `ArtifactRefResolver` (both checks), `ReadArtifactTool`, `BrowserRunnerAdapters` and `ReadDocumentRuntime` test `IntakeMessageId` explicitly. | covered by the existing AgentRunner artifact suites (full AgentRunner run) |
| QA-M1 | (test gap) | EmailIntake `AttachmentIntakeTests.IntakeAllowList_PdfOnly_PngRefused` |
| QA-M2 | (test gaps) | EmailIntake `CycleFailureTests.CredentialRefused_LeaseUnavailable_NoConnect`, `.ThreeFailedCycles_PausesIntake`, `.ArtifactQuota_ClaimAbandoned_IntakePaused_MessageStaysOnServer`, `.KeywordsNotSupported_PausesBeforeListing`; `IntakeDispatcherTests.TargetGone_FailsAndPauses` |
| QA-M3 | (test gaps) | EmailIntake `IntakeMessageStoreTests.DuplicateClaim_ProviderId_SecondLoses`, `CycleFailureTests.ProviderIds_StoredOncePerProviderId` (scripted `StubMailbox`) |
| QA-M4 | Rate-limit tests use `FrozenTimeProvider`. | EmailIntake `IntakeRateLimitTests.OverTenantLimit_LeavesMessagesOnServer`, `.LimitShared_AcrossIntakesOfTenant` |
| QA-L1 | Asserting 30 artifacts exposed two orphan attachments: the two Runners deadlocked on each other's message rows in the watermark check and the victim retried. Fixed: `CommitStoredAsync` and `SettleAsync` take the intake's lock (`UPDLOCK, HOLDLOCK` on its `IntakeMailboxState` row) first. | `ExactlyOnceTests.TwoRunners_OneItemPerMessage` (barrier at the first lease check; 30 Stored, 30 artifacts) |
| QA-L2..L5 | (test tightening) | `KillMidCycle_RestartCreatesNoDuplicate` and `CrashBeforeCommit_ReprocessedOnce` assert orphan counts; `LeaseLossMidCycle_NoDuplicate` asserts no artifact write after the loss; `PoisonMessageTests` asserts `Claimed:3` after cycle 3 and `Refused:4` after cycle 4; the sink test gives the dispatcher the capturing logger |
| Security Low (delivered audit) | `intake.message.delivered` Granted is REQUIRED and written before delivery, naming the queue item or run id the dispatcher pre-generates (`StartRunRequest.PresetRunId`, in-process only, never bound from a body); a retry that finds the existing item or run writes nothing new. | EmailIntake `IntakeDispatcherTests.DeliveredAudit_WrittenBeforeDelivery` |
| EI-C39 note | Recorded in the EI-C39 row: the target permission is a tenant-level persona check, sufficient only while `intake.manage` is Admin-only; delegating `intake.manage` requires a project-level check first. | documentation |

The EmailIntake test assembly now runs its classes one at a time (`CollectionBehavior(DisableTestParallelization = true)`): the outbox and the list of
Running intakes are database-wide, so one test's pass must never move another test's rows.

### 12.2 Re-review (revision cycle 1, 2026-11-20, branch head 2a7df92a)

**Verdict: one blocking finding (EI-R11, the residue of EI-R02).** Code read for the cycle (`git diff 774fc326..2a7df92a`); tests run on
`AgentPlatformEmail` with GreenMail on 6894: EmailIntake 141/141 (none skipped), CredentialBroker `BrokerIntake*` 11/11, AgentRunner filtered 54/54
(`MailboxCredentialSource*`, `MailboxWizardEndToEnd*`, artifact resolver, read_artifact, read_document, browser upload), PlatformApi `IntakeRunStarter*` 6/6,
WebApiGateway `Intake*` and `ConnectionWizardHttpTests` 54/54. The full AgentRunner suite was not run by this review.

| Finding | Status | Evidence |
|---|---|---|
| EI-R01 | Closed | The Broker binds the approved destination for cycle and job leases (`ProbeCredentialBrokerService`, `AssociateApprovedDestination` on `RelationalJobId ?? IntakeCycleId ?? MailboxJobId`); `MailboxCredentialSource` compares it with the normalised host it dials (null, other server or other port: clear, revoke, `ApprovedServerMismatch`, `HOST_MISMATCH`) and both `EmailIntakeCycleService` and `MailboxJobService` dial the same `connection.Target` the check used. The job snapshot is copied in the insert statement itself, read by `SqlMailboxJobStore.ClaimNextAsync` and `EfProbeIntakeReader.FindMailboxJobAsync`, and column DENYs stop the Runner and the Platform API changing it. `MailboxJob_EditRace_BrokerDecidesOnSnapshot` covers both directions of the edit race. |
| EI-R02 | Partly closed: see EI-R11 | Per-message isolation and the backoff are in place and tested; a large backlog of one tenant at quota still starves the others. |
| EI-R03 | Closed | `UX_RunHistory_IntakeMessage` is UNIQUE; `WorkflowRunService` inserts the run row before the claim and dispatch; `InProcessIntakeRunStarter` looks up by message before starting and after any failure and never releases once a row exists; the PlatformApi tests use the real starter on the real host. See EI-R12 for the one remaining state. |
| EI-R04 | Closed | `IntakeService.PutDraftDetailsAsync` and `RequestJobAsync` audit Granted (required) before the write and Denied/Error otherwise. |
| EI-R05 | Closed | Graph hosts pinned outside Development (`GraphOptionsValidatorTests`). |
| EI-R06 | Closed | `IntakeCycleMaxPerTenantPerHour` (360) and `CountIntakeCycleLeasesAsync`; cycle leases leave the probe cap and the quota, jobs stay in both; `IntakeCap_SeparateFromProbeCap` tests both directions. |
| EI-R07 | Closed | Tests present and passing; EI-C17 rendering test added in the Console (`29ae98c3`). |
| EI-R08 | Closed | `ImapMailboxClientFactory.ConnectAsync` and `MailboxCredentialSource` dispose and revoke on cancellation too. |
| EI-R09 | Closed | `IntakeArtifactHousekeeping` expires only intake artifacts (`IntakeMessageId IS NOT NULL`) older than 24 h with no `MessageAttachments` row, matched by the globally unique `ArtifactId`; it runs with the UTC time of the Runner. Tenant-agnostic by design: it can only expire unreferenced rows, never expose one. |
| EI-R10 | Closed | Explicit `IntakeMessageId` checks in `ArtifactRefResolver` (both), `ReadArtifactTool`, `RunnerBrowserUploadResolver` and `ReadDocumentRuntime` (the own-run branch now requires `IntakeMessageId IS NULL`). |

Regression checks: `StartRunRequest.PresetRunId` is set only by `InProcessIntakeRunStarter`; `RunsController`, `WorkflowRunCanceller`, the trigger and the
Skeleton build the record from their own contracts and never bind it from a body (no `[FromBody] StartRunRequest` anywhere). The delivered audit is
written before delivery and fails closed (a failed required write defers the message). `SerializeIntakeAsync` is the first statement of both
`CommitStoredAsync` and `SettleAsync`, and no other transaction takes message rows before `IntakeMailboxState`, so the order is consistent. The intake routes
check the project through `IProjectReader` (with a tenant comparison) before `IProjectAccessPolicy`.

New findings:

- **EI-R11 (Blocking, High; residue of EI-R02, cross-tenant availability, triggerable from outside).** `IntakeDispatcherService.DispatchOnceAsync` defers a
  waiting tenant's messages one row at a time, and only those in the current batch of 50 (`IntakeDispatcherHostedService.BatchSize`), one batch every ~5 s
  (`Tick`). `SqlIntakeDispatchStore.ListStoredAsync` is still global and oldest first. A tenant at its run quota whose eligible backlog is about 600 messages or
  more (12 passes x 50 within the 60 s `QuotaWait`) has its first deferred rows eligible again before the pass reaches any other tenant, so every batch is that
  tenant's and every other tenant's delivery stops for as long as the quota lasts. Anyone can send mail to a watched mailbox (there is no sender allow-list):
  at the tenant limit of 120 messages a minute, the flood that drives a tenant to its run quota builds that backlog in about five minutes. Fix: on a wait,
  defer ALL of that tenant's Stored messages in one set-based UPDATE (`WHERE TenantId = @T AND State = N'Stored'`), or make the outbox fair across tenants
  (for example `ROW_NUMBER() OVER (PARTITION BY TenantId ORDER BY StoredAt) <= k`, then order by StoredAt). Test: tenant A at quota with more than 50 x 12
  Stored messages older than tenant B's one, B's message delivered in the first or second pass.
- **EI-R12 (Medium, follow-up; platform gap).** When `StartRunAsync` fails after `InsertAsync` but before `TryClaimForDispatchAsync`/`DispatchAsync` complete
  (a DTF timeout), `InProcessIntakeRunStarter` returns the existing run and the message is marked Delivered, but nothing ever dispatches a run left `Queued`
  (no sweeper exists). That is one run, as EI-C36 requires, but the email is never processed and nothing reports it. `FailureAfterRunInsert_NoSecondRun` throws
  only after a complete start, so this state is not tested. Fix: a found run still `Queued` and never claimed is dispatched (claim, then dispatch) or marked
  Failed with a reason the intake view shows; or a platform sweeper for undispatched runs (also affects HTTP starts, so it is escalated as a platform item).
- **EI-R13 (Low, follow-up).** While a tenant waits at its run quota, the first message of each pass writes `intake.message.delivered` Granted (naming a run id
  that never comes to exist) followed by Error `RUN_QUOTA`, about two audit rows a minute per waiting tenant, for hours if the quota lasts. A Granted
  "delivered" record for an undelivered message misleads an auditor. Fix: check capacity before the Granted write, or record the attempt under a separate
  event (for example `intake.message.delivery-attempted`) and keep `delivered` Granted for an actual delivery.
- **EI-R14 (Low, follow-up; test gap).** The mapping of the real `RunQuotaExceededException` to `IntakeDispatchWaitException` in `InProcessIntakeRunStarter`
  is not tested on the real starter (`TenantAtRunQuota_OtherTenantStillDelivered` uses a fake starter that throws the wait directly). Add an
  `IntakeRunStarterTests` case with the tenant at its run quota: `IntakeDispatchWaitException`, reservation released, no run row.

### 12.3 Resolution (revision cycle 2, 2026-11-20, commit `f128f4a7`)

Every finding of 12.2 and the QA findings of the same review (QA-N1..N4) are fixed in `f128f4a7`. No migration change (the dispatcher uses existing
columns and indexes; `0059` is unchanged). Test classes are in `tests/AgentPlatform.<Suite>.Tests`.

| Finding | Fix | Proof |
|---|---|---|
| EI-R11 (Blocking) | Both fixes. (1) `SqlIntakeDispatchStore.ListStoredAsync` is fair across tenants: eligible messages are numbered per tenant (`ROW_NUMBER() OVER (PARTITION BY TenantId ORDER BY StoredAt, MessageId)`) and the batch is ordered by that number, then age, so a batch holds every waiting tenant's oldest message before any tenant's second one. (2) A wait (run quota) defers ALL of that tenant's workflow-bound Stored messages in one set-based update (`DeferTenantRunsAsync`: `WHERE TenantId = @T AND State = N'Stored'` joined to intakes with `TargetKind = N'Workflow'`; a longer backoff is never shortened; no attempt counted). Queue-bound messages of the tenant are not deferred, because the run quota does not apply to them. The rest of that tenant's workflow-bound messages in the same batch are skipped in memory. | EmailIntake `IntakeDispatcherTests.TenantAtQuota_LargeBacklog_OtherTenantDeliveredFirstPass` (A at quota with 650 Stored messages, all older than B's one; B delivered in the FIRST pass of 50; all 650 of A's deferred by one capacity check, none counted; the second pass lists none of A's), `.LargeBacklog_NoQuota_OtherTenantInFirstPass` (A's 120 older messages, no quota: one pass of 50 delivers B's message and 49 of A's), `.Outbox_RoundRobinByTenant` (A1, B1, A2, B2, A3), `.TenantAtRunQuota_OtherTenantStillDelivered` (updated) |
| EI-R12 | `InProcessIntakeRunStarter.EnsureDispatchedAsync` runs whenever the starter returns a run that already existed (found before the start, found after a raced reservation, found after a failed start). Still `Queued`: claim it (`TryClaimForDispatchAsync`, the Gateway's one conditional update; a cancellation recorded first wins and nothing is dispatched) and dispatch it with its stored input and recorded version. `Dispatched` with no engine instance (`GetStatusAsync` is null): dispatch it. A cancellation requested meanwhile is signalled, as in `WorkflowRunService`. If that dispatch fails, the starter throws: the dispatcher keeps the message `Stored` (backoff) and never marks it Delivered with a run nobody will dispatch; the next attempt dispatches. The dispatcher now always goes through the starter for a workflow target, even when it already found the run, so this check always runs. **Platform follow-up (not intake-specific):** nothing sweeps runs left `Queued`, or `Dispatched` without an engine instance, by an HTTP or trigger start that failed between the insert and the dispatch. The intake path now repairs its own runs, but a platform sweeper for undispatched runs is still needed. It is recorded for the run-start owner. | PlatformApi `IntakeRunStarterTests.FailureAfterInsertBeforeClaim_StarterClaimsAndDispatches` (throws after `InsertAsync`, before claim and dispatch: the REAL starter returns the preset run, now `Dispatched`, and the engine has the instance), `.ClaimedButNotDispatched_StarterDispatches`, `.UndispatchedRun_DispatchFailsAgain_NotReturned_RetryDispatches` (the starter's own dispatch fails: no run returned, so the message stays Stored; the retry dispatches; one run row) |
| EI-R13 | The capacity check comes first. `IIntakeRunStarter.EnsureCapacityAsync` (the real starter: the Gateway's `IRunQuotaGuard`, reconcile then check, `RunQuotaExceededException` mapped to `RUN_QUOTA`) runs for a new run BEFORE any audit record, so a waiting tenant writes nothing while it waits. The record written before delivery is now `intake.message.delivery-attempted` (Granted, REQUIRED, names the id). `intake.message.delivered` Granted is written only after the message really moved to Delivered. If the start still hits the quota (the check is not a reservation), the attempt record is followed by `intake.message.delivered` Error `RUN_QUOTA`, never by a delivered Granted. Section 7 is updated to match. | EmailIntake `IntakeDispatcherTests.QuotaWait_NoAuditRecord_DeliveredGrantedOnlyForRealDelivery`, `.QuotaHitAtStart_DeliveredErrorNotGranted`, `.DeliveredAudit_WrittenBeforeDelivery` (now: attempt record before, delivered Granted after, same item; a failed required attempt write delivers nothing and writes no delivered Granted) |
| EI-R14 | (test gap) | PlatformApi `IntakeRunStarterTests.TenantAtRunQuota_Wait_ReservationReleased_NoRun` (REAL starter, `MaxActiveRuns = 1` with one active run: `EnsureCapacityAsync` and `StartAsync` both raise `IntakeDispatchWaitException` `RUN_QUOTA`; the reservation can be taken again; no run row for the message) |
| QA-N1 | (test gap) | EmailIntake `DomainRuleTests.DispatcherBackoff_DoublesFrom30sCappedAt15Min` (-1 and 0: 30 s, 1: 60 s, 4: 480 s, 5, 10 and `int.MaxValue`: 900 s), `IntakeDispatcherTests.TwoFailures_AttemptsTwo_NextDispatchAbout60s` (database: `DispatchAttempts = 2`, `NextDispatchAt` 50 to 61 s out) |
| QA-N2 | (test gap) | PlatformApi `IntakeRunStarterTests.HostComposition_UsesRealIntakeSeams` (in a host scope: `IntakeServicePermission`, `InProcessIntakeRunStarter`, `PlatformIntakeCallerContext`, `IntakeDispatcherService` resolves, `SqlIntakeDispatchStore`) |
| QA-N3 | (test gap) | EmailIntake `ExactlyOnceTests.CycleAndDispatcher_Concurrent_EachMessageDeliveredOnce` (20 GreenMail invoices; dispatcher passes run while the cycle stores and marks; 20 Delivered, exactly one queue item per message and 20 in the queue, 20 `ServerMarkedAt`, 20 server keywords, 20 artifacts) |
| QA-N4 | `SqlIntakeRateLimiter.TryConsumeAsync` first takes the tenant's exclusive application lock (`sp_getapplock` `intake-rate:<TenantId>`, transaction-owned, 10 s timeout), so the first insert of a window is serialised. Two callers can no longer both see "no row" (a 2627 race) or over-grant. | EmailIntake `IntakeRateLimitTests.ConcurrentConsume_NeverOverGrants` (limit 3, 20 concurrent calls released by a gate: exactly 3 granted, none throws, one minute row holding 3) |

### 12.4 Final security re-review (revision cycle 2, 2026-11-20, branch head 5c48bbd1)

**Verdict: Sign-off. No blocking findings remain.** Code read for the cycle (`git diff 8eb303ca..5c48bbd1`, code in `f128f4a7`). Tests run on
`AgentPlatformEmail` (GreenMail container on 6826/6894): EmailIntake 156/156 (none skipped; includes `IntakeDispatcherTests`, `IntakeRateLimitTests`,
`ExactlyOnceTests`), PlatformApi `IntakeRunStarter*|IntakeDispatcher*` 11/11. The full AgentRunner suite was not run by this review (as instructed).

| Finding | Status | Evidence |
|---|---|---|
| EI-R11 (Blocking) | Closed | `SqlIntakeDispatchStore.ListStoredAsync` numbers eligible rows per tenant and orders by that rank, so a batch of 50 holds every waiting tenant's oldest message first. On a wait, `DeferTenantRunsAsync` defers all of the tenant's workflow-bound Stored messages in one parameterised statement (tenant from the message row, never shortens a longer backoff, no attempt counted). `TenantAtQuota_LargeBacklog_OtherTenantDeliveredFirstPass` (650 older messages, B delivered in the first pass, one capacity check, second pass lists none of A's) and `Outbox_RoundRobinByTenant` pass. Leaving queue-bound messages undeferred is correct: the run quota does not govern queue items, deferring them would extend one tenant's run-quota wait to an unrelated delivery path, and the round-robin listing already bounds that tenant's share of each batch. |
| EI-R12 | Closed | `InProcessIntakeRunStarter.EnsureDispatchedAsync` runs on every "run already exists" return path. Tenant scoping: the run id comes from `FindRunForMessageAsync(tenantId, messageId)` and is re-read with `GetByIdAsync(id, tenant)` before the (id-only) conditional claim, so another tenant's run cannot be claimed or dispatched; the input is read tenant-scoped. Concurrency: the claim is the Gateway's one `WHERE Status = 'Queued' AND NOT EXISTS (cancellation)` update; for a Dispatched row the engine is asked first, and a racing second create is refused by the DTF SQL provider while the first instance is Pending or Running (default `@DedupeStatuses = 'Pending,Running'`), so the worst case is one thrown attempt, the message stays Stored, and the next pass finds the instance. A failed repair dispatch propagates, so the message is never Delivered with an undispatched run (`UndispatchedRun_DispatchFailsAgain_NotReturned_RetryDispatches`). The platform-wide sweeper for HTTP and trigger starts is correctly escalated, not intake-specific. |
| EI-R13 | Closed | `EnsureCapacityAsync` (reconcile, then `IRunQuotaGuard.EnsureCapacityAsync`; refusal mapped to `RUN_QUOTA`) runs before any record for a new run; `intake.message.delivery-attempted` is the REQUIRED pre-action record; `intake.message.delivered` Granted is written only after `MarkDelivered*` succeeded; a quota hit after the attempt record writes delivered Error. Registered in `IntakeAuditEventTypes` with identifier-only attributes; section 7 updated. Tests `QuotaWait_NoAuditRecord_DeliveredGrantedOnlyForRealDelivery`, `QuotaHitAtStart_DeliveredErrorNotGranted`, `DeliveredAudit_WrittenBeforeDelivery` pass. |
| EI-R14 | Closed | `IntakeRunStarterTests.TenantAtRunQuota_Wait_ReservationReleased_NoRun` uses the real starter and real quota guard. |

Regression checks: the `sp_getapplock` resource in `SqlIntakeRateLimiter.TryConsumeAsync` is built in T-SQL from the `@TenantId` uniqueidentifier parameter
(no string concatenation in C#); any negative return (timeout -1, deadlock -3, error -999) rolls back and throws, the exception leaves the message unclaimed and
the cycle ends `CYCLE_FAILED`, so the limiter fails closed (nothing consumed, nothing stored, mail stays on the server). The lock timeout (10 s) is below the
command timeout (30 s). A quota wait writes no audit record; it is not an authorization decision, so this matches the owner's audit rule.

Follow-ups (hardening, not blocking):

- **EI-H1 (Low).** `IntakeHostAdapters.cs:286-301`: for a Dispatched run with no engine instance and a cancellation already recorded, `EnsureDispatchedAsync`
  dispatches and then signals the cancel (the `WorkflowRunService` pattern). Since the cancellation is known before the dispatch here, the repair path could
  mark the run Cancelled instead of starting it. The orchestration is cancellation-aware, so the exposure is a run that starts and is cancelled at once.
- **EI-H2 (Low, availability).** `SqlIntakePlatformStores.cs:404`: the round-robin `ROW_NUMBER()` sorts the whole eligible outbox each tick (about 5 s), and
  `DeferTenantRunsAsync` scans the filtered `IX_IntakeMessages_Outbox` (leading `StoredAt`). This is bounded by the per-tenant rate limit, but an index on
  `(TenantId, StoredAt) WHERE State = N'Stored'` would make both cheap under a multi-tenant flood. Next free migration number when taken.
- **EI-H3 (Low, test gap).** No test covers `EnsureDispatchedAsync` with a cancellation recorded on a Queued run (claim refused, nothing dispatched), or a
  cross-tenant message/run pair (the code is correct by reading; the property is unverified by a test).
