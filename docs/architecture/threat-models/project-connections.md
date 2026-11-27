# Threat note: project connections and shared logins (`build-project-connections`, part A)

<!-- File: project-connections.md. Threat note for part A of "project connections" (brief .claude/skills/build-project-connections/SKILL.md; owner, 2026-11-26): a project reaches a tenant
     connection only through an explicit, approved LINK; the link chooses which Credential asset (login) that project signs in with and which operations it may read; the Credential Broker issues the
     link's login at run time and the Runner refuses early with a plain error. Written for the Security Engineer's acceptance review, following credential-logins.md and connection-wizard.md.
     Controls SE-P01 to SE-P17 are the Security Engineer's design review amendments (brief section D9); each names the test that proves it. Part B (the Data tab, views and queries) and the
     Console are not covered. -->

- **Status:** written with the build, 2026-11-26. A change to a control after review goes back to the Security Engineer.
- **Inputs read:** the brief and its D9 amendments; `docs/secrets.md`; `docs/audit.md`; `credential-logins.md`; `connection-wizard.md`; `PolicyEvaluatorService`, `CredentialBrokerService`,
  `ProbeCredentialBrokerService`; `DefinitionToolRuntime`, `PinnedToolBinding`, `SqlRunAttributionReader`; migrations 0069 and 0070; `SqlRevisionBindingReader`.
- **Words:** "the link" is a row of `connectors.ProjectConnectionLinks` (one project, one connection) and its immutable revisions; "the login" is a Credential asset that points at a vault entry by
  (target type, scope name); "the frozen pair" is that pair copied into the revision at request time; "the requested pair" is the pair a run asks the Broker for (the declaration, the connection's
  Active pair); "the issued pair" is the frozen pair of the link's Approved revision, which is what the Broker reads from the vault.

## 1. Scope

In scope: the three link tables and their triggers, carry-over (0070), the link routes (their authorization is covered by the Platform API tests and the brief; this note covers the run-time half), the
Broker's link decision and issue (run leases and email intake cycle leases), the Runner's early gate and failure semantics, the binding reader's treatment of link revisions, and the audit.
Out of scope: part B, the Console, production vault writers, "Test this link".

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| A1 | Which vault entry a project's run reads | A project borrowing another project's login reads data it was never approved for. |
| A2 | The link's frozen pair | It is the one input that selects a vault entry at issue time; it must be what the approver saw. |
| A3 | The approval path (a second person) | A link approved by its requester, or edited after approval, defeats the control. |
| A4 | The operation list of a Selected link | It limits what a project may read through a login that could read more. |
| A5 | The binding of a pair to a destination | A login valid at one host must not be delivered to another. |
| A6 | The audit trail | It must say whose login a run used without becoming a second copy of any secret. |

## 3. Actors and trust boundaries

- **A project admin** may request and change links of their project; may add a login for their project. **Not trusted** for the pair, the tenant, the project of a run or the operation.
- **A `connectors.publish` holder** approves; never the requester (code and SQL).
- **The Runner** is a trusted service principal but **asserts** the operation key; it holds only read access to the link tables (the principal cannot write them).
- **The Broker** is the authority for which credential is issued; it reads the link tables read-only, with a fresh read on every lease.
- **A run's model and workflow author** are untrusted: arguments cannot choose a tenant, project, connection, pair or operation key (the Runner takes them from the run and the pinned tool).

## 4. Decisions

- **D2 / SE-P08 (owner decision 5): connection approvers see every project's links** (project name and login name) on a connection's Projects tab and in the approval view: an exception to the project 404 rule, because approving a link needs it. `connectors.manage` holders without access to a project see only its name. Recorded here as the reviewed trade-off.
- **D4: the Broker decides, the Runner checks first.** The Runner gate gives an early plain error and the only enforcement for a connection with no credential; the Broker enforces for every credentialed call and issues the link's login. Both read the link fresh (no cache).
- **The requested-pair checks stay exactly as the approvers saw them** (declaration, connection Active pair, binding rule, quota); the link only chooses **whose** vault entry fills the connection's login. A carried-over link names the connection's own pair, so issuance is byte-for-byte today's.
- **A refusal fails the step, it is not handed to the model and it is not retried** (`LinkRefused`, node `Validation`): the model cannot fix a missing link, and a retry cannot either.

## 5. Controls (each with its proof)

| # | Control | Proof |
|---|---|---|
| SE-P01 | **Pair provenance.** The frozen pair must be (a) the connection's own Active pair, (b) a login registered for the link's project, (c) a tenant login via a shared asset, or (d) an unregistered pair via a shared asset; a pair registered to another project is refused whichever asset names it; case (a) wins (SE-P16). Checked on request, change, approve and choices (Platform API), and again by the Broker **at issue time** with a fresh read (`LinkPairProvenanceRule`); a failure is `LinkLoginInvalid`. | `ProjectLinkPolicyTests.Provenance_Cases`, `ProjectLogin_IsRefused_ForTheNullProjectLink`, `BrokerProjectLinkTests.PairRegisteredToAnotherProject_IsRefused_ByTheBroker` (a forged link row), `SharedAsset_AllowsAnUnregisteredPair_ProjectAssetDoesNot` |
| SE-P02 | **Link-only pairs are Bound.** A pair named by a Pending or Approved revision of a live link is "referenced": a connection-less lease for it is `HostBindingRequired`. | `LinkBindingTests.IsScopeReferenced_CountsPendingAndApprovedLinkRevisionsOfLiveLinks`, `BrokerProjectLinkTests.ConnectionLessLease_ForALinkOnlyPair_IsHostBindingRequired` |
| SE-P03 | No overwrite of an existing vault entry by an add (the scope derivation refuses any pair the tenant already uses). | `CredentialLoginProjectSqlTests` (Platform side) |
| SE-P04 | Who may replace a login (project admin only for the project's own login; `connectors.publish` when in use). | Platform side tests |
| SE-P05 | An Approved link revision counts in the binding reader: its pair is "ever approved" and its destination is the connection's Active destination, so a Draft elsewhere is `ScopeBoundElsewhere` for Test, Discover and run. `CredentialHostRules.Decide` is unchanged. | `LinkBindingTests.ApprovedLink_BindsItsPairToTheConnectionsDestination`, `RemovedOrForeignLink_BindsNothing` |
| SE-P06 | Maker-checker really in the database (insert trigger requires Pending with a requester; one Approved and one Pending revision per link; the hosts' principals cannot disable the trigger or write the tables). | Migration 0069 tests (`ProjectConnectionLinkSchemaTests`); every test seed in this branch goes through the legal path (Pending, then a second user approves) |
| SE-P07 | **A connection's login change stops links that use the old login.** A frozen pair equal to a Superseded or Discarded pair of the same connection that differs from the Active pair is `LinkLoginInvalid` in the Broker and `LINK_LOGIN_INVALID` in the Runner gate with the plain message. | `BrokerProjectLinkTests.LoginReplacedOnTheConnection_StopsTheLink`, `ProjectLinkRunnerTests.LoginReplacedOnTheConnection_IsRefused_AndRelinkingFixesIt`, `ProjectLinkPolicyTests.ReplacedPair_IsInvalid_ButTheActivePairWins` |
| SE-P09 | Carry-over is narrow and complete; no audit rows are written by the migration (`Origin = CarriedOver` is the record). | Migration 0070 tests; `scripts/report-project-links.sql` |
| SE-P10 | Approve re-checks and races (one transaction; any change is 409 `LINK_CHANGED`). | Platform side tests |
| SE-P12 | **Audit shows what was issued.** The legacy issuance row, the platform trail and every Runner delivery audit (HTTP, relational, mailbox, browser secure text) carry the ISSUED pair plus `linkId` and `linkRevisionId`; the trail also the requested pair. The 403 for a link denial is a fixed text plus a `code`; it never names the pair, the link or the project. | `BrokerProjectLinkTests.TwoProjects_EachRunIsIssuedItsOwnLinksLogin_AndTheAuditSaysWhichWasIssued`, `ProjectWithNoLink_IsDenied_ProjectNotLinked_WithNoLease`, `ProjectLinkRunnerTests.RealBroker_IssuesTheLinksLogin_AndAnUnlinkedProjectRequestsNoLease`, `BrokerDatabaseLoginSourceTests.RunCall_LeaseOfTheLinksLogin_IsAccepted_AndAuditedWithTheIssuedPairAndTheLink`, `MailboxCredentialSourceTests.LeaseOfTheLinksLogin_IsAccepted_AndTheAuditNamesTheIssuedPairAndTheLink` |
| SE-P13 | **Run-time reads.** The Runner gate's link read and the Broker's are fresh (no cache; only the run's project, which cannot change, may be cached); the NULL-project lookup uses `ProjectId IS NULL`, never "any link"; the Broker reads `RunSnapshot.ProjectId` with the tenant join (an unknown definition makes the run unknown: fail closed); the gate runs before the Relational and Browser dispatch. | `BrokerProjectLinkTests.UngroupedRun_UsesTheNullProjectLink_AndOnlyThat`, `RemovedLink_RefusesTheNextLease`, `RealRunReader_ReadsTheRunsProject`, `RealLinkReader_ReadsFreshFacts`, `ProjectLinkRunnerTests.UngroupedRun_UsesTheNullProjectLink_AndOnlyThat`, `RemovedLink_RefusesTheNextCall`, `TheGate_RunsBeforeTheRelationalAndBrowserDispatch` |
| SE-P15 | **Inventory.** The legacy `AssetReaderService` lease path through the Assets service's `HttpCredentialBrokerClient` is composed only with `credentialBrokerReachable: false` (the Platform API passes it; `UnreachableCredentialBrokerClient` never calls the Broker) and no host reads `IAssetReader`; `TcpLoopbackSessionProvider` is registered only by `AddAgentRuntime`, which no production host calls. Queue step 14 (Send email) must use the link path when built. | Inspection (grep of the composition roots), recorded in the report |
| (D4) | A Selected link refuses a missing or unlisted operation key in the Broker and in the Runner; an All link ignores the key; a pending change has no effect until approved; a Pending first request is no link; a removed link refuses the next lease. | `BrokerProjectLinkTests.SelectedLink_RefusesUnlistedOperations_InTheBroker`, `PendingChange_HasNoEffect_UntilApproved`, `PendingOnlyLink_IsNotALink`; `ProjectLinkRunnerTests.SelectedLink_RefusesAnUnlistedOperation_AndRunsAListedOne`, `PendingRequestIsNoLink_AndAPendingChangeHasNoEffect` |
| (D4) | Connection tests, relational jobs and mailbox jobs keep the connection's own login. | `BrokerProjectLinkTests.ConnectionTest_StillUsesTheConnectionsOwnLogin` |
| (D4) | An intake cycle is issued its project's link login and pauses `PROJECT_NOT_LINKED` without one. | `BrokerProjectLinkTests.IntakeCycle_UsesItsProjectsLink_AndIsDeniedWithoutOne`, `CycleFailureTests.ProjectNotLinked_PausesTheIntakeAtOnce_NoConnect`, `MailboxCredentialSourceTests.BrokerLinkDenial_IsRefusedAsProjectNotLinked` |
| (D4) | A refusal fails the step: `Validation`, not retried, not shown to the model; `tool.run` fails `Validation` with the same message. | `ToolPlatformFaultTests.LinkRefused_StopsTheLoop_ModelNotCalledAgain_ErrorNotHandedBack` (AgentHarness), `ProjectLinkRunnerTests.AgentStep_WithALinkRefusal_FailsValidation_TheModelIsNotToldAndNothingIsRetried`, `ToolRunStep_WithALinkRefusal_FailsValidation_WithThePlainMessage` |

## 6. Abuse cases

| Abuse | Outcome |
|---|---|
| A project borrows another project's login (a link row naming it, forged into SQL, or an asset re-pointed after approval) | The Broker re-checks provenance at issue time with a fresh read: `LinkLoginInvalid`. The frozen pair cannot change after insert (trigger); an asset in use cannot change its pair, kind or project, or be deleted (409 `CREDENTIAL_ASSET_LINKED`). |
| A link approved by its own requester | Refused in code (`MAKER_CHECKER`) and by the insert and update triggers. |
| A removed link still used by a running run | The next lease and the next Runner call refuse (fresh reads). A lease already issued lives until its TTL (R-P2). |
| An operation added later reaching a "pick" link | Only listed keys exist as rows; an added operation is not granted. |
| A pending change taking effect early | Runs use `ApprovedRevisionId` only; a Pending revision is ignored. |
| A project admin learning which logins exist elsewhere | The project side never shows other projects' links; the approval view's "also reaches" is by pair for approvers only. |
| A forged operation key | The Runner takes the key from the pinned tool; the Broker only checks it is in the link (R-P1, R-P2). |
| Migration over-granting | Narrow, complete carry-over; every link and its login are listable with `scripts/report-project-links.sql`; the owner can remove any not wanted. |

## 7. Residual risks (recorded, not closed here)

**Revision cycle 1 control (SE-A02).** A manage holder could submit a Draft at another host with the pair of a link that was removed (or whose revision was superseded) because only live links bound a pair. The binding reader now counts Approved and Superseded revisions of any link, removed included, as "ever approved" and Pending, Approved and Superseded revisions as referenced; the Approved destinations still come from live links only, so such a Draft is `ScopeBoundElsewhere` for Test, Discover and run. Proven with the real reader (`LinkBindingTests`).

- **R-P1 (SE-P11).** A Selected link grants operation keys; a tool runs the operation under that key in its pinned definition version. Part A does not compare manifest elements across versions (a later version could change what a key reads). Closed in part B (named queries and views).
- **R-P2 (SE-P14).** `OperationKey` is asserted by the Runner (the Broker only checks it is in the link); a connection with no credential is enforced only by the Runner gate; removing a link does not end a lease already issued (until its TTL) or an already logged-in browser session (until the run ends); `CredentialKind` is self-declared metadata (the Runner's shape checks are the real control); a shared login reused at another approved destination is allowed by design and the approver relies on "also reaches"; the approver never sees the account behind a login.
- **R-P3.** A browser secure-text lease or a mailbox Test/Discover job denied by the Broker for a link reason surfaces as the existing credential refusal, not the plain link message (the Runner gate runs first, so this is a race only).
- **R-P4.** The Broker issues the frozen pair at the destination the binding rule approved for the REQUESTED pair; a shared login used at several destinations is therefore delivered to each approved destination (by design, SE-P14).
- **R-P5 (SE-A06).** The pending operation rows of a link revision are not frozen by a hash at request time, and the link tables have no application-role grant split (the Platform API's login can write them directly). The triggers still enforce immutability of approved content and maker-checker, but a holder of the application database role could alter the operation rows of a Pending revision before approval. Closing it needs the application-role grant split (`app_role`); recorded, not closed in revision cycle 1.

## 8. Revision 3: logins only from the vault, and the existence check (owner, 2026-11-26; SE-R01 to SE-R08)

**What changed.** The platform no longer takes, stores, returns, logs, traces or audits a login value, and no component of the platform writes a login: the Console shows the logical vault entry name and the field names, the vault team stores the value, and the Credential Broker (the only component with a vault identity for customer logins) answers "is it there?" through a queue. Replace (PUT) is retired.

**New asset.** The answer of the check: whether a named vault entry exists. **New trust boundary.** The Platform API is on the platform side of the vault wall: it has no right on `credentials/*`, not even metadata; the Broker's vault identity gains read of metadata or the dynamic role (HashiCorp `database/roles/t*`), never a new value right.

**Abuse cases.**
- *The existence check as an oracle for another tenant's entries.* The request needs the asset (the usage route's visibility: the same 404 for a missing, another tenant's and an unreachable project's asset, then 403), so a caller can only ask about pairs it can already see; the pair comes from the asset row, never from the client; the entry name is built from the caller's own tenant id; the Broker re-validates every row before any vault call (SE-R03: both segments pass the naming rule, the tenant has a registry row for the pair, the requester is a user of that tenant); the request is rate limited (10 per user per 10 minutes, 60 per tenant per hour) and audited (`credentials.login.vault-check-requested`, `credentials.login.vault-checked`, never the entry name). *Residual:* the answer still tells a person who may see a login whether the vault team has stored it; that is the purpose.
- *A forged check row* (the Platform API writes the queue): the Broker trusts nothing in the row (see above); a row for an unregistered pair, a foreign requester or a bad segment ends Failed / Unknown with no vault call.
- *The Runner or another `runner_restrictions` member answering checks.* The grants are by DENY only (SE-R02): `runner_restrictions` may update only `Status`, `Result`, `CheckedAt` and `ClaimedAt`; the Platform API may not update or delete. *Residual:* the Runner shares the role and could write the four answer columns; the answer is display-only (it decides nothing at run time) and accepted.
- *A row that never finishes blocks the one-Pending slot.* A Pending row older than 5 minutes is closed Failed / Unknown; the claim is atomic (`UPDATE ... OUTPUT` with `READPAST`).
- *A vault error read as "not there".* Every error, timeout or permission problem is Unknown, never Absent (SE-R04); per backend only the vault's own not-found (HashiCorp 404, Azure 404 or no enabled newest version, Conjur 404 or no version, a deleted or destroyed KV version) is Absent. *Residual:* Conjur answers 404 for a variable the Broker's identity may not see, so a visibility problem shows as Absent (documented).
- *`LOGIN_NOT_IN_VAULT` as an oracle for a caller that fails policy.* It is decided only from the backend's not-found result AFTER every Broker policy check (run, link, provenance, scope, hosts, quota; SE-R05), and audited before the 403; a caller that fails policy never reaches the backend. *Residual:* a caller that PASSES policy for a connection (a project with an approved link) learns whether that link's entry exists; that is the point of the message.
- *The entry name in the step error.* The Runner derives it with the shared naming rule from the link's frozen pair and the run's own tenant, shows the LOGICAL name only (never an adapter's mount, prefix or physical name, SE-R06), and never logs it or puts it in a span or an audit record. Owner decision: it may appear in the step error shown to the project.
- *Showing the wrong name.* The shown name and the check follow the branch the Broker's backend really takes (one shared decision in `StoreBackedSecretBackend`; `CredentialLogins:VaultEntryForm` on the Platform API and the Runner must match it; the Broker logs a warning at start when its backend is dynamic).
- *Silent reuse of an entry name.* Creating a login marks the scope row (`CreatedAsLoginAt`), so the pair is Taken even if the asset is later deleted (SE-R07).
- *The dev script.* No parameter carries a value; Development only; writes only inside `scripts/.logs` with no links; the file is git-ignored and plain text (SE-R08).
- *Revision 3 acceptance fixes (SE-R3-01 to SE-R3-08).* The retired replace route still declares its audit event, so each call writes one Denied row (`LOGIN_REPLACE_RETIRED`, asset id only; SE-R3-01). **SE-R3-02 control:** the vault-check routes and the saved-logins list require the pair's `security.TenantCredentialScopes.ProjectId` to be null or equal to the asset's project (the idea of `LinkPairProvenanceRule`), so a project-A asset that points at project B's registered pair gets the same 404 on both routes and `notChecked` in the list, and can neither read nor queue a check on B's pair. SE-R3-03: reusing a reserved-unwritten scope marks `CreatedAsLoginAt` under the scope lock. SE-R3-04: the Broker's `LoginNotInVault` denial row in `security.CredentialAuditLog` fails closed. SE-R3-05: the KV metadata path is built once as `{Mount}/metadata/{PathPrefix}`. SE-R3-06: an Azure `nextLink` is followed only on the vault's own host, https and port (anything else is Unknown). SE-R3-07: the bash dev script never exits inside the locked section, so the lock file is always removed. SE-R3-08: the `credentials/*` refusal also covers the platform provider's warm-up and refresh.
- *Residual SE-R3-09.* `platform_api_restrictions` cannot restrict INSERT by column, so a compromised Platform API could insert a `Done`/`Present` check row. It is display-only (nothing at run time reads it), and bounded by the one-Pending unique index and the rate limits; accepted.

**Residual risks (new).** R-P6 the existence oracle above (tenant scoped, rate limited, audited); R-P7 the Runner's shared role can write the four answer columns; R-P8 Conjur's 404 for an invisible variable reads as Absent; R-P9 (pre-existing) Azure's `SecretName.Flattened` maps `/` to `-`, so names could collide within one tenant if a target type contained a hyphen (the three login target types do not); R-P10 the platform cannot tell whether the stored value has the right fields, only that the entry exists (the Runner's shape checks are the control); R-P11 a test host that polls the shared queue would answer another test's rows (every Broker test host turns the poll off). R-P3 above is narrowed: a browser secure-text lease denied because the login is not in the vault is now the plain link refusal.
