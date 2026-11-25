# Threat note: queue consumer (`build-queue-consumer`)

<!-- File: queue-consumer.md. Threat note for build-queue-consumer (brief .claude/skills/build-queue-consumer/SKILL.md; pre-start conditions C1..C8 in
     .claude/build-status.md): a Queue trigger type, one start-run seam, a lease-guarded worker in the Platform API that claims queue items and starts one
     run per item, the outcome of the run written back to the item, retries, a per-trigger concurrency limit inside the tenant quotas, and crash recovery.
     Written by the Backend Dev BEFORE the code, for the Security Engineer to review. Controls are numbered QC1..QC31 (QC26 to QC31 are the email attachment grant, added at the merge of master); every row names where it is enforced and
     the test that proves it. Style follows connection-wizard.md. The Security Engineer's review is appended as section 10 when it is done. -->

- **Status:** written before build, 2026-11-20. A change to a control after build starts goes back to the Security Engineer.
- **Inputs read:** the brief and ledger row above; `docs/audit.md`; `docs/architecture/decisions/0005-execution-machines.md` (only so the start seam holds no host or
  machine assumption); `IQueueConsumer`, `EfQueueConsumer`, `EfQueueMaintenanceService`; `IWorkflowRunService`/`WorkflowRunService` (promoted-version rule, quota guard,
  run-start gate); `InProcessWorkflowRunTrigger` (service principal, trigger verifier, idempotency reservation); migrations 0016 (queues), 0040 and 0041 (service accounts,
  deny writes), `SqlRunStatusRecorder` (what the Runner writes), `FinalStatusOf` (a run that ends on a failing terminal node is recorded `Completed` with output
  `Succeeded=false`).
- **Words:** MUST and MUST NOT are requirements. "Same not-found" means a foreign id is answered exactly like a random id. "The item" is a row of `queues.QueueItems`.

## 1. Scope

In scope: the `Queue` trigger type and its admin routes (create, enable and disable, change the limit, delete); the start-run seam (`ITriggeredRunStarter`) shared by
cron, webhook and queue starts; the queue worker (claim, start, outcome, sweep) in the Platform API under a SQL lease; the item-to-run link; the consumer service identity;
audit of trigger changes and item outcomes.

Out of scope: a queue node inside workflows, dispatcher templates, SLA or priority scheduling, bulk re-queue, machines and run requests (ADR 0005), Console work.

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| QA1 | Tenant and project boundary around queues, items, workflows and runs | An item or a run crossing it is a cross-tenant or cross-project data leak or action. |
| QA2 | The run-start path (quota guard, promoted-version rule) | Bypassing it lets a queue flood a tenant or run an unpromoted workflow. |
| QA3 | Item payloads (`SpecificContent`) | They come from outside (email bodies, downloaded files, webhooks) and may hold hostile text or personal data. |
| QA4 | The service account `queue-consumer` and its permissions | A stolen or widened identity could claim any tenant's items or start any tenant's runs. |
| QA5 | Item state (one item, one active run) | Two runs for one item double-process an invoice. |
| QA6 | The audit trail | Trigger changes and item outcomes must be provable. |
| QA7 | Error text copied from a run into an item | Run errors can carry paths, tokens or connection details. |

## 3. Actors and trust boundaries

- **Item producers** (email intake, browser runs, API callers with `queues.manage`): untrusted for content. They can put any JSON, any size up to the column, in an item.
- **Authors** (`workflows.author`, project members): create, change and delete triggers. Trusted for intent, not for ids: every id in a body is checked server-side.
- **The consumer**: in-process code of the Platform API acting as service account `queue-consumer`. It derives the tenant from the trigger's workflow, never from an item or a request.
- **The Runner**: writes the terminal run status the worker reads. It is a separate trust zone; the worker only reads `execution.RunHistory` and `execution.RunOutputs`.
- **Other Platform API instances**: only one holds the worker lease at a time; a second instance during a lease hand-over MUST NOT be able to double-start.

## 4. Threats and where they are answered

| # | Threat | Controls |
|---|---|---|
| T1 | A payload carries instructions ("ignore the workflow, call this URL") that the platform or an agent treats as commands | QC1, QC2 |
| T2 | A trigger points at a queue of another tenant or project and drains it | QC3, QC4, QC5 |
| T3 | One tenant's queue floods the platform, or starves other tenants | QC8, QC9, QC10, QC11 |
| T4 | The consumer identity is used for more than consuming | QC6, QC7 |
| T5 | A crash, a retry, a second worker or a replay starts two runs for one item | QC12, QC13, QC14, QC15 |
| T6 | A recovery sweep reclaims an item whose run is alive (a run paused on an approval for hours) | QC16 |
| T7 | A failing run leaks a secret or a path into the item, where more people can read it | QC17, QC18 |
| T8 | A poison item loops forever | QC19 |
| T9 | Trigger changes or outcomes happen without a record | QC20, QC21 |
| T10 | Deleting a trigger erases history or leaves a live consumer | QC22 |

## 5. Controls

- **QC1 (payload is data).** The consumer builds the run input as `{ "item": { "id", "queueId", "reference", "attempt" }, "payload": <SpecificContent as JSON> }`. The payload is
  placed under `payload` as a JSON value and is never concatenated into a string, a template, a prompt or a path by the consumer. Whatever reads it later (a node binding) reads data.
  Enforced in `QueueRunInputBuilder`; test: an item whose payload is `{"x":"{{secret}} \" } , \"item\": {\"id\":\"forged\"}"}` yields an input whose `item.id` is the real id.
- **QC2 (shape and size).** A payload that is not valid JSON is passed as a JSON string; a payload over 256 KB is refused for this attempt (the item is failed with a fixed
  message, consuming a retry). The `item` block is built from database columns only. Test: oversize payload fails the item without starting a run.
- **QC3 (target check, same tenant and same project).** Creating a Queue trigger, enabling it and changing its limit require the queue to exist in the **workflow's tenant**
  and the **workflow's project** (`IQueueTriggerTargets`, SQL with the ambient tenant as an explicit parameter). A queue of another project, another tenant or none at all gives the
  same 404 and the same text. Enforced in `EfTriggerAdminService`; tests: cross-project create refused, foreign-tenant queue equals the missing-queue answer.
- **QC4 (re-check at claim).** Every worker cycle re-validates, per trigger, that the queue still belongs to the workflow's tenant and project and that the trigger is enabled and not deleted;
  otherwise nothing is claimed, a warning is logged and a coalesced `Denied` audit row is written. Test: queue moved to another project after create claims nothing.
- **QC5 (tenant derived, never supplied).** The tenant comes from the workflow that owns the trigger (`IWorkflowTenantLookup`). The claim statement joins `queues.WorkQueues` on
  that tenant (existing `ClaimNextSql`). `ProcessedByConsumerId` is the trigger id, so `CompleteAsync` and `FailAsync` can only touch items that trigger claimed. Test: two tenants,
  one trigger, only its own queue's items move.
- **QC6 (identity).** The consumer is service account `queue-consumer`, with `svc.queues.consume` and `svc.runs.start-for-trigger` only, seeded by migration; `app_role` cannot write the
  tables (0041 deny). It has no persona and is not a `tenancy.Users` row. Deactivating the account or removing a permission stops claiming and starting at the next cycle. Test: with the permission removed
  nothing is claimed.
- **QC7 (no crossover).** `EfQueueConsumer` accepts either a user holding `queues.manage` or a service principal holding `svc.queues.consume` (checked through the principal-aware checker
  for that account). A user id is never looked up in the service set and a service id never in personas. Users still need `queues.manage`.
- **QC8 (concurrency limit, atomic with the claim).** A Queue trigger has `maxConcurrency` (default 1, at least 1, at most the tenant ceiling `tenancy.TenantQuotas.MaxQueueTriggerConcurrency`,
  default 5). The claim takes an application lock for the trigger and counts the trigger's InProgress items in the same transaction as the claiming UPDATE, so two workers cannot both pass the
  check. The ceiling is applied at create and update (a value above it is refused with 400) and again every cycle (the limit used is the minimum of the two). Test: limit 2, six items, two workers racing, never more than two InProgress.
- **QC9 (tenant quota, never bypassed).** Every start goes through `IWorkflowRunService.StartRunAsync` (quota guard and run-start gate). A quota refusal releases the claim **without** consuming
  a retry, writes a coalesced `queues.item.deferred` audit row and stops claiming for that tenant for the rest of the cycle. Test: quota at the boundary.
- **QC10 (promoted-version rule, never bypassed).** A workflow not promoted to the served environment is refused by the same call; the claim is released without consuming a retry, the refusal is
  logged and audited (`NOT_PROMOTED`) and the trigger is skipped for the cycle. The refusal is visible through the audit log and the item stays New.
- **QC11 (bounded work per cycle).** At most 50 starts per trigger and 200 outcome reconciliations per cycle, so one huge queue cannot hold the lease loop.
- **QC12 (link before start).** A link row `(ItemId, Attempt, RunId, TriggerId, ClaimedAt)` is inserted with a **pre-assigned run id** before the run is started; `UNIQUE (ItemId, Attempt)` and
  `UNIQUE (RunId)` make a second link impossible. `StartRunRequest` carries the pre-assigned id (set only by in-process callers; no HTTP route accepts it). A crash after the run starts therefore
  never loses the link.
- **QC13 (idempotent start).** The idempotency key is `queue-item-<item>-<attempt>` (hashed by the start seam together with the trigger id) and reserved in the Gateway idempotency store before the start; a retry of the same attempt
  finds the completed reservation and starts nothing; a failed start releases it. Test: the same attempt started twice yields one run.
- **QC14 (two workers).** The worker runs under a SQL lease (one leader), and the claim itself is one conditional UPDATE with `UPDLOCK, READPAST`; even two lease holders racing (lease hand-over, or the test) never claim an item twice. Writes after the claim are tied to the claim too (QC32).
  Test: two worker instances, one item, exactly one run.
- **QC15 (one active run per item).** An item is claimed by exactly one trigger at a time (status InProgress with that consumer id); a new attempt exists only after the item left InProgress.
- **QC16 (sweep and live runs).** A link joins a run row only when the run is of the same tenant and the same trigger as the link (`rh.TenantId = q.TenantId AND rh.TriggerId = l.TriggerId`, in the reconcile, the active-run check, the sweep and the undispatched-run repair), so a foreign run row that happens to carry a link's run id is never reconciled, asked about, failed or counted as alive
  (test `QueueSqlIntegrationTests.LinkJoin_RequiresTheSameTenantAndTrigger_*`). The stale-claim sweep skips an item whose **current claim** has a link whose run row exists (active or finished and not yet reconciled). A run paused on an approval is `Paused`
  and is never reclaimed. An item with no link, or a link whose run row never appeared, is reclaimed once the claim is stale. Tests: worker crash between claim and start recovered; sweep leaves an item with a paused run alone.
- **QC17 (finished runs reach the item).** A set-based reconcile joins InProgress items claimed by a trigger to terminal `execution.RunHistory` rows and applies the outcome once: Completed with
  output `Succeeded` not false is `Successful`; Completed with `Succeeded=false` (a failing terminal node), Failed and Cancelled (including a rejected approval) are failed through `FailAsync`. A run the
  engine ended without a recorded status is finalised by the existing engine observation (`IEngineRunObserver`, `IRunStatusRepairWriter`), at most 25 runs per cycle, only runs active for more than 10 minutes, and each run at most once per 5 minutes (a run paused on an approval is asked about, found alive and left alone);
  a run that was never dispatched (`Queued` or `Dispatched` with no engine instance, active for more than 10 minutes) is failed with category `Transient` and a fixed detail. Test: run crash recoverable.
- **QC18 (error text).** The message written to the item is built from the run's error category and detail (or the output summary), passed through the shared run text redaction filter, stripped of file paths and URL
  query strings, control characters removed and capped at 2,000 characters, with the run id appended. No token, secret, vault path or connection string is copied. Test: a detail containing a bearer token,
  a connection string and a Windows path comes out without them.
- **QC19 (retry limit).** `FailAsync` re-queues until `MaxRetries`; each retry is a new run (new attempt, new link). After the limit the item stays `Failed` with the last error and the last run id.
  A start that throws something other than a quota, promotion or permission refusal leaves the claim and the link as they are (nothing is started twice): the stale-claim sweep (no run row) or the engine recovery (a run row) resolves it, each pass consuming a retry, so a poison item ends Abandoned or Failed.
- **QC20 (audit of triggers).** Trigger created, updated, enabled, disabled and deleted write `triggers.trigger.*` through `IAuditWriter`, Granted for the applied change and Denied (with a fixed reason) for a refused
  one (400, 404). Ids only; never a webhook secret or its hash. **The change and its Granted row stand or fall together:** the route runs the admin service's change and the required Granted write inside ONE database transaction
  (`ITriggerAdminService.RunAtomicallyAsync`: a transaction on the registry context, so the service's `SaveChanges` joins it; the audit writer uses its own connection). If the Granted write throws, the transaction is rolled back
  (nothing was visible to any other reader, so no worker can claim from an applied-but-unaudited trigger), the route answers 503 when the production writer's `AuditWriteException` is thrown (the capture filter maps it; an unhandled non-audit exception would be a 500) and no trigger row stays changed (create leaves no row; update, enable, disable and delete leave the previous
  configuration, `IsEnabled` and `DeletedAt`). This is the "apply then audit, undone if the audit fails" shape rather than "Granted first": a created trigger has no id until it is applied, and an audit row for a change that then
  failed would be the WA-F12 case; here no Granted row exists unless the change committed (the Granted row is committed just before the registry transaction, a crash in that tiny window leaves a Granted row for a change that did not commit, never the reverse).
  The four mutating routes also declare `[Audited]` (platform audit, `docs/audit.md` 6a) with these same `triggers.trigger.*` types and set the pipeline's `Handled` fact after their own write, so the request pipeline writes no duplicate (the master types `workflows.trigger.created` and `workflows.trigger.enabled-changed` are retired). A 401 or 403 never reaches the handler and is written once by the gateway-wide `access.*` rows.
  A refusal's Denied write stays best effort. Tests: `QueueTriggerRoutesHostTests.Create_WhenTheGrantedAuditWriteFails_*` and `ChangeEnableDisableDelete_WhenTheGrantedAuditWriteFails_*` (an audit writer that throws on Granted trigger events).
- **QC21 (audit of items).** `queues.item.run-started`, `queues.item.succeeded`, `queues.item.failed` (with `willRetry`), `queues.item.deferred` and `queues.item.recovered` are written with the consumer's service
  caller context, tenant, project, workflow and run id typed, and ids and counts as attributes. Never the payload, never an error text. Item events are best effort (the item and the link are the durable record and a
  failed audit write must not cause a second start); a failed write is logged with the exception type only.
- **QC23 (account and trigger type).** The start seam ties the acting service account to the trigger type: `queue-consumer` may start only on a `Queue` trigger, `trigger-scheduler` only on `Cron` and `Webhook` triggers, any other account on none (decided by the account id, never the
  client id the caller reports). `ITriggerCallerVerifier.IsEnabledTriggerAsync` takes the allowed type names and the type is part of the SQL predicate. Tests: `QueueConsumerHostTests.QueueConsumerAccount_CannotStartARunOnACronOrWebhookTrigger`,
  `TriggerSchedulerAccount_CannotStartARunOnAQueueTrigger_ButCan_OnCron`, `TriggerCallerAuthorizationTests.EfTriggerCallerVerifier_ChecksTheTriggerType`.
- **QC24 (the pre-assigned run id stays in process).** `StartRunRequest.PresetRunId` (named `RunId` before the merge with master) is set only by `TriggeredRunStarter` and the email intake run starter (`IntakeHostAdapters.cs`). Test: `StartRunRequestRunIdArchitectureTests` (source scan: no other `new StartRunRequest(` names or passes a run id; reflection: no Api contract type of a start or trigger request exposes a run id).
- **QC25 (options validated at startup).** `QueueConsumerOptions.Validate()` runs in `AddQueueConsumer`: `MaxPayloadBytes` above zero and not above 1 MiB, `StaleClaimThreshold` at least 2 minutes, the poll, check and recheck intervals above zero and each per-cycle maximum above zero; an invalid
  value stops the host at startup naming the setting. Tests: `CycleFakeTests.Options_*`, `AddQueueConsumer_RefusesInvalidOptionsAtStartup`.
- **QC26 (grant before dispatch).** A run started for an email-born queue item has exactly one `intake.MessageArtifactGrants` row, written **before** the orchestration is dispatched, so a workflow may read the attachments in its first step. The grant has a foreign key to the run row, so it is written by the one start seam after the run row is committed and before the dispatch claim: `StartRunRequest.PreDispatch` (an `IRunPreDispatchContributor`, host-neutral, ids only) is invoked by `WorkflowRunService`; if it throws, the still-Queued run is cancelled and nothing is dispatched. No second start path; the HTTP start route never sets it. Tests: `QueueEmailGrantHostTests.EmailBornItem_RunGetsExactlyOneGrant_BeforeDispatch_AndMayReadIsTrue` (a spy dispatcher records that the grant existed at dispatch; `MayReadAsync` true for the run, false for another), `WorkflowRunServiceTests.StartRunAsync_PreDispatchContributor_RunsAfterInsert_BeforeDispatch`, `CycleFakeTests.StartHook_*`.
- **QC27 (the message is found server-side).** The message is `intake.Messages WHERE QueueItemId = item AND TenantId = queue tenant AND ProjectId = queue project` (`IQueueItemMessageLookup`, parameterised SQL), never the item's `Reference` (anyone with `queues.manage` can add an item with any Reference). A NULL project never matches; an item no message links gets no grant and runs normally; two messages claiming one item are refused. Tests: `QueueEmailGrantHostTests.ItemWithEmailReferenceButNoMessageLink_GetsNoGrant_AndRunsNormally`, `WorkflowMovedToAnotherProject_NothingIsClaimedOrGranted`.
- **QC28 (a grant that cannot stand stops the run).** `GrantAsync` re-checks that message and run share tenant and project. If it answers false the hook writes a Denied `intake.artifact-grant.created` row, the run is cancelled and not dispatched, and the item is failed with the fixed reason `ATTACHMENT_GRANT_REFUSED` (audited `queues.item.failed`; a retry gets a new run and its own grant). Tests: `QueueEmailGrantHostTests.GrantThatCannotStand_RefusesTheStart_NothingDispatched_RunCancelled`, `CycleFakeTests.PreDispatchRefusal_FailsTheItemWithTheReasonCode_AndAuditsIt`, `WorkflowRunServiceTests.StartRunAsync_PreDispatchContributorThrows_*`.
- **QC29 (one grant per attempt's run; no inheritance; DB role).** Each attempt has its own run id and its own grant; a retry does not reuse the first run's grant and the Gateway's rerun path (`WorkflowRunCanceller.RerunAsync`) sets neither `IntakeMessageId` nor a pre-dispatch contributor, so a rerun cannot read. Migration 0060 denies UPDATE and DELETE on the grants to `platform_api_restrictions` (the Platform API role; the rows go only by cascade with their message), mirroring `runner_restrictions` in 0059. Tests: `QueueEmailGrantHostTests.RetryRun_GetsItsOwnGrant_AndARerunGetsNone`, `QueueConsumerAccountTests.PlatformApiRestrictions_DenyUpdateAndDeleteOnArtifactGrants`.
- **QC30 (permission).** The grant is gated by the new service permission `svc.intake.grant-artifacts`, held ONLY by `queue-consumer` (seeded in 0060; `app_role` cannot write the service tables, 0041) and checked in the database before every grant. Revoking it stops the start of email-born items: the item is deferred (`CONSUMER_DENIED`) without a retry, nothing is dispatched, no grant is written; items no message links still start. Tests: `QueueEmailGrantHostTests.RevokedGrantPermission_StopsTheStartOfEmailBornItems_ButNotOthers`, `QueueConsumerAccountTests.GrantArtifactsPermission_IsHeldOnlyByTheQueueConsumer`, `Account_HoldsExactlyItsThreeServicePermissions`.
- **QC31 (the grant audit is required).** `intake.artifact-grant.created` (ids only: messageId, itemId, runId, triggerId; caller = the queue-consumer service principal) is a REQUIRED write, made before the grant. If it fails nothing starts (the run is cancelled, no grant) and the claim is released without consuming a retry (`AUDIT_UNAVAILABLE`, audited as a deferral). A grant-store failure does the same (`GRANT_UNAVAILABLE`, with an Error row). Tests: `QueueEmailGrantHostTests.AuditFailure_StartsNothing_ReleasesTheClaimWithoutARetry`, `CycleFakeTests.PreDispatchDeferral_ReleasesWithoutRetry_AndStopsTheTrigger`.
- **QC22 (delete).** Deleting a trigger sets `DeletedAt` and disables it (history keeps its foreign keys); the worker, the scheduler, the webhook route and the trigger verifier ignore it. Items it claimed and has
  not finished are recovered by the sweep. Test: a deleted trigger claims nothing.

## 6. Audit actions added by this chunk

`triggers.trigger.created|updated|enabled|disabled|deleted` (category `triggers`; typed tenant, project, workflow; attributes triggerId, triggerType, queueId, maxConcurrency);
`queues.item.run-started|succeeded|failed|deferred|recovered` (category `queues`; typed tenant, project, workflow, run; attributes itemId, queueId, triggerId, attempt, willRetry);
`intake.artifact-grant.created` (category `intake`; typed tenant, project, workflow, run; attributes messageId, itemId, runId, triggerId; required write).

## 7. Residual risks

- A hostile payload still reaches the workflow as data. What an agent does with it is governed by the agent contract and tool permissions, not by this chunk.
- Release-without-retry on a permanent promotion problem re-claims the same item every cycle (an audit row at most once per window). A trigger on an unpromoted workflow is visible, not harmful.
- The audit write of an item event is best effort; a lost write leaves the item and link rows as the evidence.
- The sweep's stale threshold (default 10 minutes) bounds recovery time for a crash between claim and link; a slow claim-to-link gap longer than that would reclaim an item whose run was just starting. The link
  insert follows the claim immediately and the sweep ignores any claim that has a link, so this needs a crash.

## 8. Tests that prove the controls

| Controls | Tests |
|---|---|
| QC1, QC2 | `RuleTests.RunInput_*`, `CycleFakeTests.OversizePayload_FailsTheItem_AndStartsNoRun` |
| QC3, QC4 | `QueueConsumerHostTests.CreateQueueTrigger_RefusesAnotherProjectAndAnotherTenant_*`, `CycleFakeTests.TargetInAnotherProject_ClaimsNothing`, `MissingQueue_ClaimsNothing` |
| QC5 | `QueueConsumerOperationsIntegrationTests.ClaimWithinLimit_ForeignTenantQueue_ClaimsNothing`, `CompleteAsync_WrongConsumer_*` (existing) |
| QC6, QC7 | `QueueConsumerOperationsIntegrationTests.ServicePrincipal_NeedsTheConsumePermission_*`, `QueueConsumerHostTests.RevokingTheConsumerPermission_StopsClaiming`, `QueueConsumerAccountTests.RuntimeRole_CannotWriteTheServiceTables` (the 0041 deny: the runtime database role cannot write the service tables) |
| QC8 | `ClaimWithinLimit_RacingWorkers_NeverExceedTheLimit` (barrier start, 20 rounds; fails when the application lock is removed), `ClaimWithinLimit_AtTheBoundary_*`, `ClaimWithinLimit_IsPerConsumer`, `CycleFakeTests.ClaimLimit_IsTheLowerOfTheTriggerLimitAndTheTenantCeiling`, `QueueTrigger_LimitIsCappedByTheTenantCeiling_*` |
| QC9, QC10 | `CycleFakeTests.QuotaRefusal_*`, `NotPromoted_*`, `QueueConsumerHostTests.TenantQuota_AtTheBoundary_*`, `NotPromotedWorkflow_*` |
| QC11 | `CycleFakeTests.PerCycleBound_Starts_StopsATriggerAtTheBound`, `PerCycleBound_OutcomesAndEngineChecks_AreAppliedToTheReaders` (small bounds that really bound a cycle) |
| QC12, QC13 | `QueueSqlIntegrationTests.Link_*`, `QueueConsumerHostTests.EndToEnd_*`, `ReplayingTheSameItemAndAttemptKey_StartsExactlyOneRun` |
| QC14, QC15 | `QueueConsumerHostTests.TwoCyclesRacing_*` (barrier start), `TwoHosts_UnderTheLease_*` (run counts per item first, leadership asserted only once stable) |
| QC16 | `QueueSqlIntegrationTests.Sweep_RecoversCrashes_AndNeverReclaimsAnItemWithALiveOrFinishedRun`, `Cycle_LeavesAPausedRunAlone_*`, `QueueConsumerHostTests.WorkerCrashBetweenClaimAndStart_*` |
| QC17 | `RuleTests.Outcome_*`, `QueueSqlIntegrationTests.Cycle_RecoversACrashedRun_*`, `Cycle_FailsARunThatNeverReachedTheEngine_*`, `Cycle_CompletesTheItemOfASuccessfulRun_Once` |
| QC18 | `RuleTests.ErrorText_*`, `QueueConsumerHostTests.RetryLimit_*` |
| QC19 | `QueueSqlIntegrationTests.Cycle_RetryLimit_EndsFailed_*`, `Cycle_CancelledRun_AtTheRetryLimit_EndsFailed_*`, `QueueConsumerHostTests.RetryLimit_EndsFailed_*` |
| QC20, QC21 | `QueueConsumerHostTests.EndToEnd_*` (audit rows in `audit.AuditEvents`), `TenantQuota_*`, `RetryLimit_*`, `WorkerCrash_*`, `QueueTriggerRoutesHostTests` (including the failing-Granted-write tests), `CycleFakeTests.AlreadyStarted_AuditsTheLinksReservedRunId` |
| QC23, QC24, QC25 | see the controls above |
| QC26 to QC31 | `QueueEmailGrantHostTests.*` (real host, real SQL, spy dispatcher, failing audit writer), `WorkflowRunServiceTests.StartRunAsync_PreDispatch*`, `CycleFakeTests.StartHook_*`, `NoHook_*`, `PreDispatchRefusal_*`, `PreDispatchDeferral_*`, `QueueConsumerAccountTests` (permission held only by the consumer, role denies), `StartRunRequestRunIdArchitectureTests` (only the seam sets `PreDispatch`) |
| QC22 | `QueueConsumerHostTests.Delete_IsSoft_AndTheWorkerIgnoresADeletedTrigger`, `QueueTrigger_CannotBeFiredThroughTheWebhookRoute` (a Queue trigger has no shared secret, so a wrong secret is the only case the route can see), `QueueTriggerTests.EvaluateAsync_*` (an evaluation never fires, including with a secret hash planted in the configuration and supplied correctly) |

**What the tests do NOT cover.** The Runner's real finalisation of a run (its guarded status recorder) is replicated by hand in the tests (`FinishRunAsync` in the host tests, `SeedRunAsync` in the SQL tests), because the orchestration engine is not served in tests. A change to the Runner's recorder would not be caught here; the contract these tests rely on is
"a finished run has a terminal `Status`, a `CompletedAt` and, for a failing terminal node, `Completed` with an output whose `Succeeded` is false" (`SqlRunStatusRecorder`, `FinalStatusOf`).

## 9. Open questions for the owner

None blocking. Noted: the tenant ceiling lives in `tenancy.TenantQuotas` (no Console field yet, set by SQL); Cron and Webhook triggers can now also be deleted (soft).

## 10. Review follow-ups (revision cycle 1, 2026-11-20)

Security review blocking finding B1 (trigger change committed before its required Granted audit row): fixed as QC20 describes, for all four routes (create, update, enable and disable, delete). Non-blocking findings fixed in the same cycle:

- N1 link joins carry the tenant and trigger of the link (QC16).
- N2 the architecture test for the pre-assigned run id (QC24).
- N3 account and trigger type are tied together (QC23).
- N4 tests for QC11, QC13, the Queue trigger never firing, and QC6 listed in the test map (section 8).
- N5 options are validated at startup (QC25).
- N6 an already-started answer audits the link's reserved run id, and logs when the seam answered a different id.
- QA findings: the racing-claim test starts its workers at one instant (a barrier) over 20 rounds and fails when the application lock is removed; the racing-cycles host test uses a barrier; a Cancelled outcome test; the finished-runs test names which items failed; `TwoHosts_UnderTheLease` asserts run counts per item and leadership only once stable; the hand-replicated Runner finalisation is recorded in section 8.

## 10b. Review follow-ups (revision cycle 2, 2026-11-20)

- **NB1 / QC32 (item writes tied to the claim).** Complete, fail and release in the consumer cycle go through `IQueueConsumerOperations.CompleteClaimAsync / FailClaimAsync / ReleaseClaimAsync(itemId, consumerId, claimedAtUtc)`, whose UPDATE adds `StartedAt = claimedAtUtc` to the WHERE (the spec's `IQueueConsumer` signatures are unchanged). The claim time comes from the link (`l.ClaimedAt`, carried on `FinishedItemRun`) or from the claimed item (`item.StartedAt`) in every cycle path: outcome reconcile, defer, fail, discard (payload too large) and pre-dispatch failure. A stale write (the item was re-claimed, released or resolved since) returns false, is logged at Information and changes nothing; it never throws, so the cycle goes on. What holds under two lease holders: the claim is atomic; the reads drop out once the claim moves on; a late write of a worker that lost the lease cannot hit another worker's newer claim of the same item. What does not: `FailUndispatchedRunAsync` is keyed to the run id and the Queued/Dispatched guard, not the claim, which is safe because it only fails a run that no engine instance exists for. The old "safe under two workers" wording in `SqlQueueRunLinkStore.cs` was corrected. Tests: `QueueConsumerOperationsIntegrationTests.ClaimTiedWrites_WithAStaleClaimTime_ChangeNothing` (real SQL: claim, release, re-claim, then stale release, fail and complete change nothing), `CycleFakeTests.EveryItemWrite_CarriesTheClaimTime`, `StaleClaim_IsANoOp_NotAnException`.
- **NB2 (undispatched run left Queued).** `WorkflowRunService.CancelUnstartedAsync` is best effort; if the cancel fails the run stays Queued and holds a quota slot. In the cycle, a pre-dispatch refusal or deferral first asks `IQueueRunLinkStore.IsRunStillQueuedAsync`; when the run is still Queued the cycle releases and fails nothing and discards no link, so the claim and link stay and the existing engine check (a Queued run with no engine instance after `RunCheckAfter`) fails the run, and the outcome step then retries the item. Tests: `PreDispatchRefusal_WithRunStillQueued_LeavesTheClaimAndLink`, `PreDispatchDeferral_WithRunStillQueued_LeavesTheClaimAndLink`.
- **NB3.** QC20's failure answer is 503 for the production `AuditWriteException` (500 only for an unhandled other exception). Test: `QueueTriggerRoutesHostTests.AllRoutes_WhenTheGrantedAuditWriteThrowsAuditWriteException_Answer503_AndRollBack`.
- **NB4 (known limit).** The enable/disable route is declared `.Audited(TriggerAuditEventTypes.Enabled)`. `EndpointAuditFacts` can set facts and a reason code but not the event type, and the owner asked for no new audit mechanism, so a pipeline Error or unreached-denial row for a failed DISABLE is typed `triggers.trigger.enabled`. The handler's own Granted row for an applied disable is typed `disabled`. Reading the audit: treat `enabled` rows on that route as "enable or disable".
- **NB5 (runner cannot insert grants).** Migration 0060 adds `DENY INSERT ON intake.MessageArtifactGrants TO runner_restrictions` (idempotent; also applied by hand to AgentPlatformOwnerTest). Nothing in the Runner inserts grants (the grant store is only called by the Platform API's `QueueEmailArtifactGrantHook`). `IntakeGrantMigrationTests` asserted the old design (the Runner MAY insert, denies = DELETE,UPDATE); it now asserts INSERT is denied too (DELETE,INSERT,UPDATE).
- **NB6.** `StartRunRequestRunIdArchitectureTests.NoOneAssignsPresetRunIdOrPreDispatch_OutsideTheAllowedFiles` also flags any `PresetRunId =` or `PreDispatch =` assignment (initializer or `with`) outside the declaring record, the start-seam request, TriggeredRunStarter and (PresetRunId only) the email intake starter.

## 11. Merge of master and the email attachment grant (2026-11-20)

Master (platform audit `12b0d1e9`, email intake `81405543`, migration 0059) was merged into the branch; the queue migration is now `0060_Queues_ConsumerLinks.sql`. The email intake's open point (Q1, EI-C27: a run that claims the queue item of an email must be able to read its attachments) is closed by QC26 to QC31. Security review is requested for QC26 to QC31 (credential-adjacent: a new service permission, a required audit write, a grant that widens what a run can read).

Remaining email-side follow-ups (not done here, listed so they are not lost):
- The read rule (`SqlIntakeArtifactAccess.MayReadAsync`) does not require the reading run to be non-terminal: a finished run that holds a grant can read the attachments later. Tenant and project are still required, and the Console read routes keep their own project check.
- A queue item that an email created and a person re-queues (manual re-queue of Failed or Abandoned) starts a new run with its own grant by the same rule; there is no cap on how many runs may hold a grant for one message.
- The grant is not removed when the run is deleted or the intake is stopped (it goes with the message by cascade).
- `intake.Messages.QueueItemId` is assumed unique per item; the lookup refuses two messages for one item (`MESSAGE_AMBIGUOUS`) instead of guessing, and no unique index states it.
