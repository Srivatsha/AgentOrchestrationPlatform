# Threat note: queue dispatch and run results (`build-queue-dispatch`)

<!-- File: queue-dispatch.md. Threat note for build-queue-dispatch (brief .claude/skills/build-queue-dispatch/SKILL.md, queue step 13): the "Add to queue"
     step (queue.add_item) and its service route, the "Read queue items" step (queue.read_items) and its service route, run results saved on the queue
     item (terminal Result, QueueOutcomeMapper), and the item read API additions. Written by the Security Engineer at design review, BEFORE any code.
     Controls are QD-C01..QD-C21; the brief amendments they require are QD-A01..QD-A10 (section "Security design review amendments" in the SKILL.md).
     Inherits queue-consumer.md (QC1..QC32), tabular-files.md (TF-C*), email-intake.md (EI-C*) and docs/audit.md, and weakens none of them. -->

- **Status:** design review, 2026-11-28. Verdict: **go with amendments** (QD-A01..QD-A10). A change to a control after build starts goes back to the Security Engineer.
- **Inputs read:** the brief; `queue-consumer.md`, `tabular-files.md`, `email-intake.md`; `ApprovalTaskEndpoints` (`.Audited(...).RequireCaller(PrincipalKind.Service, ...)`, same 404 for a
  foreign or missing run); `QueueOutcome.cs`; `QueueRunInput.cs`; `SqlRunAttributionReader` (tenant-filtered, cached 10 minutes); `ServiceTokenIssuer` (RS256, tenant-scoped,
  2-minute token, client `agent-runner`); `EfQueueWriter` (insert-first Reference that **returns the existing item's id** on a clash); `QueuesController` (item list: no content,
  any project member who can see the queue); `MappingEvaluator` (credential assets refused, 128 KB cap); migrations 0015 (Author holds `queues.manage`), 0016, 0040, 0045
  (`runner_restrictions`), 0049, 0059, 0060.
- **Words:** MUST / MUST NOT are requirements. "Same 404" = status, body and headers identical to a random id. "The run" = the run named in the route.

## 1. Assets

| # | Asset | Why it matters |
|---|---|---|
| QDA1 | Queue items of a project | Each item makes a performer run do real work (post an invoice, log into an ERP). A forged or duplicated item is a forged or duplicated action. |
| QDA2 | Row values that become item content | Come from a file nobody on the platform wrote: hostile text, formula strings, personal and bank data. |
| QDA3 | Run results on items | Shown in Runs > Queues and read back by summary workflows (later emailed, step 14). May carry personal data; must never carry a secret. |
| QDA4 | Item content read back by the read step | Includes email bodies of email-born items (EA2). |
| QDA5 | Platform capacity | Queues feed runs; a flood starves the tenant's quota and the consumer. |
| QDA6 | Audit trail | Proof of which run added which item, and of every refusal. |

## 2. Actors and boundaries

- **Workflow author** (Author persona: already holds `queues.manage`, so the step gives authors no new reach). The step's power is bound to a **promoted** workflow version
  (runs only start from the promoted version of the served environment), so the maker-checker of promotion reviews where items go.
- **Run starter** (`runs.start`): starts the reviewed workflow; never chooses the queue.
- **File / email author** (fully untrusted): chooses every row value and therefore the content, reference and batch id bindings.
- **Runner** (`agent-runner` service token): trusted to run graphs, but a compromised Runner is in scope: it holds the signing key and can mint a token for any tenant.

| Boundary | Crosses | Rule |
|---|---|---|
| QB1 Runner -> Platform API `/internal/v1/runs/{runId}/queue-items[/read]` | queue id, node key, content, reference, batch id | service principal only; tenant from token; project from the run; queue and node checked against the run's own pinned graph |
| QB2 Platform API -> `queues.*` | insert / select | the only writer; Runner has no DB write path (QD-C02) |
| QB3 Item -> performer run input | payload | data under `payload` (QC1); provenance in `item.source` (QD-C12) |
| QB4 Performer run output -> item `OutputData` | declared result | explicit declaration only, capped, redacted (QD-C14) |
| QB5 Item -> Read queue items output -> summary run | items, results, optional content | `untrusted:true`, capped, same project, audited (QD-C16) |

## 3. Threats

| # | Threat | Closed by |
|---|---|---|
| QT1 | A run writes to another project's or tenant's queue (binding, forged body, foreign run id) | QD-C03, C04, C05 |
| QT2 | Probing: telling "other tenant/project" from "missing" | QD-C03, C17 |
| QT3 | An ended run (or a stolen run id) keeps adding items | QD-C03 |
| QT4 | Compromised Runner token adds items anywhere in a tenant | QD-C04, C10, C11, residual QD-R1 |
| QT5 | Runner bypasses the API and writes `queues.*` directly | QD-C02 |
| QT6 | Idempotency abuse: replay adds duplicates; key reuse with other content; key collision drops genuine items; Reference clash returns another run's item | QD-C06, C07, C08 |
| QT7 | Queue flooding / backlog / self-feeding queues (a performer adding to its own queue, A->B->A) | QD-C09, C10, C11 |
| QT8 | Hostile row data steers a performer agent or a later system (prompt injection, formula injection, JSON key smuggling) | QD-C09, C12, C13 |
| QT9 | A performer's raw output (agent text, HTTP body) lands on the item as its "result" without the author asking | QD-C14 |
| QT10 | A secret or credential reaches a result, a log or the audit chain | QD-C14, C17, C18 |
| QT11 | Result or content renders as markup in the Console (XSS, link spoofing, bidi) | QD-C14, C15 |
| QT12 | Read step exposes content beyond its audience or across projects; changes items | QD-C16 |
| QT13 | Unaudited add, refusal or read | QD-C17 |

## 4. Controls

| Id | Control | Where | Proof (test) |
|---|---|---|---|
| QD-C01 | **Service-only routes.** Both routes under `/internal/v1`, `.Audited(...).RequireCaller(PrincipalKind.Service, svc.queues.add-from-run / svc.queues.read-from-run)`. The two codes are granted to `agent-runner` only (no persona, no other service account). A user token, a service token without the code, or a token of another service account is refused and the 401/403 audited. | `QueueDispatchEndpoints`, migration | user token 403; `email-intake` and `queue-consumer` tokens 403; migration test: codes held only by `agent-runner` |
| QD-C02 | **No Runner write path (QD-A02).** The migration adds `DENY INSERT, UPDATE, DELETE ON SCHEMA::queues TO runner_restrictions` (deny-only role, 0045 pattern; idempotent). An architecture test asserts no `AgentRunner.*` project references `QueuesService.Infrastructure` or names a `queues.` table. | migration, architecture test | migration test reads `sys.database_permissions`; source scan |
| QD-C03 | **One scoping helper for both routes.** Tenant from the validated token only. In one parameterised read, filtered by tenant in every join: the run exists for the tenant; its status is **read fresh, never from a cache** (the Runner's 10-minute `SqlRunAttributionReader` cache is not reused server-side, QD-A08) and is not `Completed`, `Failed` or `Cancelled`; its project comes from its workflow definition (validated with `IProjectReader`); the queue exists in that tenant with `ProjectId` equal to the run's project; a NULL project on either side refuses. Every refusal is the **same 404** (empty body). Comment on the helper: membership is not the question, so `IProjectAccessPolicy` is not used. | `RunQueueScope` (Application) + SQL reader (Infrastructure) | identical-404 test over: other tenant's run, unknown run, ended run (each of three statuses), run without project, unknown queue, other tenant's queue, other project's queue (byte-compare responses) |
| QD-C04 | **The queue must be one the run's own graph names (QD-A01).** The server loads the run's pinned workflow version (immutable; cache by version id is allowed) and requires a node whose id equals the node id part of `nodeKey` (add) or the body's `nodeId` (read), whose type is `queue.add_item` / `queue.read_items`, and whose pinned `QueueId` equals the body's `queueId`. Otherwise the same 404. This makes "QueueId is not bindable" a server-side fact and limits a compromised Runner to queues that a promoted workflow of an active run already names. | scoping helper | test: body queue of the same project but not in the graph -> 404; node id of another type -> 404 |
| QD-C05 | **No identity in the body.** Body contracts carry no tenant, project, user or run field; unknown members are refused (`JsonUnmappedMemberHandling.Disallow`) with 422 `QUEUE_REQUEST_INVALID` (fixed text, no echo of the input). Route body limit 128 KiB (add) and 4 KiB (read) set on the endpoint so Kestrel never buffers more. | endpoints | test: `tenantId`/`projectId` member -> 422; 200 KiB body -> 413 before deserialisation |
| QD-C06 | **Node key.** Built by the Runner only from orchestration state (node id plus the For Each iteration path, deterministic on replay; never a clock or a new GUID); server grammar `^[A-Za-z0-9_.#-]{1,300}$`, node id part before the first `#`. | executor, endpoint | grammar tests; replay test shows the same key |
| QD-C07 | **Insert-first idempotency.** Filtered unique index `(QueueId, AddedByRunId, AddedByNodeKey) WHERE AddedByRunId IS NOT NULL`. On any unique violation the server **first** looks up `(QueueId, run, nodeKey)`: found and content, reference and batch id equal (compare canonical text) -> 200 `duplicate:true` with that item id; found but different -> 409 `QUEUE_KEY_REUSED`, Denied audit (a bug or tampering; fail closed, never update the row). A duplicate never changes a row and is only ever found within the same run (no cross-run oracle). | new writer method | parallel identical calls (barrier) -> one row; activity retry -> one row; same key other content -> 409 and no change |
| QD-C08 | **Reference clash is a failure, never someone else's item (QD-A03).** The existing `IQueueWriter.AddItemAsync` returns the *existing* item's id on a Reference clash; the run path MUST NOT use that behaviour. A clash that is not this run's own `(run, nodeKey)` row is 409 `QUEUE_REFERENCE_EXISTS` with no item id. | new writer method | test: Reference of an intake item -> 409, response holds no id |
| QD-C09 | **Content shape.** A JSON object at the top level; at most 64 KiB UTF-8 after re-serialisation; depth at most 16; duplicate property names refused; stored as the server's re-serialised text (never the raw request bytes). `reference` at most 400, `batchId` at most 100; both refuse C0/C1 controls, bidi overrides/isolates and zero-width characters. Fixed codes, no silent cut. | Domain rule + endpoint | one test per rule |
| QD-C10 | **Caps exact under concurrency (QD-A04).** Count and insert run inside one transaction under `sp_getapplock` on `queue-add-run:<runId>` then `queue-add-queue:<queueId>` (fixed order): at most 500 items per run (counted in the table over all queues), at most 10,000 New+InProgress per queue (429 `QUEUE_BACKLOG_FULL`). Options validated at startup, lower-only (a value above the default is refused). | writer, options | parallel calls at 499 -> exactly 500; backlog boundary test |
| QD-C11 | **Dispatch depth and self-feed (QD-A05).** New column `DispatchDepth TINYINT NULL` (NULL = not added by a run). Server computes the caller's depth through `queues.QueueItemRuns` (run -> item): a run not started for an item has depth 0, else the item's depth (NULL = 0). The new item gets caller depth + 1; above **2** (option, lower-only) -> 422 `QUEUE_DISPATCH_DEPTH`. A run started for an item of queue Q may not add to Q -> 422 `QUEUE_SELF_FEED`. | writer | A->A refused; A->B allowed; A->B->C refused at depth 3 |
| QD-C12 | **Provenance marker in the run input (QD-A06).** `QueueRunInput` adds to the `item` block, from database columns only: `"source": "run"` when `AddedByRunId` is set, else `"source": "other"`; `"addedByRunId"` and `"batchId"` (null when absent). Nothing is added inside `payload` (it stays the author's shape, QC1). Additive and backward compatible. `source:"run"` states where the item came from, **not that its content is trusted**: help text and the node description say so. | `QueueRunInput` | existing QC1 test still passes; new test: run-added item carries the three fields, a payload containing `"item":{"source":"run"}` cannot forge them |
| QD-C13 | **Values stay data.** Row values are bound into content as JSON values (MappingEvaluator single pass, never re-scanned, never concatenated into a prompt, path or SQL by the platform). The performer gets them under `payload` as email items do. Author rule documented: one browser per agent step. Any later CSV/sheet writer neutralises leading `= + - @ \t \r` (TF-R4). | executor, docs | content with `{{secret}}`, `=HYPERLINK()` and JSON-looking text arrives byte-identical under `payload` |
| QD-C14 | **Result is declared, capped, redacted (QD-A07).** The terminal node with `Result` set outputs exactly `{ "queueItemResult": { ... } }`; the mapper reads **only** `queueItemResult` and never a `result` key (agent outputs carry `result`; a carried-forward agent or HTTP output must not become the item's result). Result: JSON object, at most 16 KiB, depth at most 8; the shared run-text redaction filter applied to every string value **and key** at every depth; controls and bidi stripped; credential assets already refused by `BindingResolver`. Over the cap or unreadable: `OutputData = {"runId","attempt","resultError":"RESULT_TOO_LARGE" or "RESULT_INVALID"}` (never cut short silently). A failed, cancelled or `Succeeded=false` item stores no result. | `TerminalNodeExecutor`, `QueueOutcomeMapper` | existing performer whose last node is an agent -> no result stored; 17 KiB -> `resultError`; redaction marker test; failed item -> no result |
| QD-C15 | **Display.** `QueueItemSummary.result` is parsed JSON (or null) on the existing list route with its existing project rules; no new route exposes content. The Console slice (later) renders keys and values as plain text only: no HTML, Markdown or auto-linking. | API, Console (later) | API test: result returned only on a visible queue; foreign queue 404 as today |
| QD-C16 | **Read step.** Scoping QD-C03 + QD-C04 (read body gains `nodeId`, QD-A01). Strictly SELECT with tenant and queue predicates, no lock hints that claim, no UPDATE in the code path (test: row versions unchanged). `MaxItems` 1..500, `SinceHours` 1..720, date range validated. Output `untrusted:true`, at most 256 KiB else `QUEUE_READ_TOO_LARGE`; `truncated` true only with `takeFirst`. `IncludeContent` default false. Content of an email-born item may hold artifact ids; they confer no read (grants are per run, QC26..QC29, EI-C27). | read service | filter, cap and no-change tests; artifact id in read content -> read-document refused for the summary run |
| QD-C17 | **Audit.** `queues.item.added-by-run` Granted, **required**, written inside the insert's transaction before commit (audit failure -> rollback, 503, nothing added); a duplicate is audited Granted with `duplicate:true` (best effort). `queues.item.add-denied` and `queues.items.read-by-run` Denied for every refusal (best effort), reason codes: `RUN_NOT_FOUND` (missing or other tenant), `RUN_NOT_ACTIVE`, `RUN_NO_PROJECT`, `QUEUE_NOT_FOUND` (missing or other tenant: one code), `QUEUE_OTHER_PROJECT` (same tenant only), `NODE_NOT_IN_GRAPH`, `QUEUE_KEY_REUSED`, `QUEUE_REFERENCE_EXISTS`, cap and shape codes. `queues.items.read-by-run` Granted (required, before the response) with `count`, `truncated`, `includeContent`, `statusFilter` (enum name) and booleans `hasBatchFilter`, `hasDateFilter`. Typed: tenant, run's project, run, queue, item, node id. **Never** content, reference, batch id, result, date values or the node key's bound parts. | endpoints, audit provider | audit rows exist for granted, duplicate and each denial; column scan for markers placed in content, reference, batch id and result |
| QD-C18 | **Logs, errors, telemetry.** NLog and spans carry ids, sizes, counts and codes only. Every 4xx is a fixed text keyed by code; no exception message, model-binding message or input excerpt is echoed. | endpoints, executor, client | memory-target log test with markers at all levels |
| QD-C19 | **Runner client.** Token minted per request (`ServiceTokenIssuer`, internal audience). 404 -> `QUEUE_NOT_FOUND`, 409/413/422/429 -> their codes, never retried; only timeouts and 5xx -> `QUEUE_UNAVAILABLE` (Transient), safe by QD-C07. The executor never logs the body. | `HttpQueueDispatchClient` | real-host test with a real `HttpClient` |
| QD-C20 | **Promotion and graph rules (QD-A10).** `PromotionGraphValidator`: `QueueId` a well-formed GUID **and** a queue of the workflow's project (required, not "if the validator already resolves"). Neither node is in `SubWorkflowAllowedNodeTypes`. `QueueId` is not in `NodeBindings.Bindable`. | validator, catalog | validator tests; bindable-key parity test |
| QD-C21 | **Stable codes.** Every failure code has fixed text; no value appears in a node failure, a run output error or the item. | `QueueDispatchCodes` | every-code-has-fixed-text test |

## 5. Residual risks

- **QD-R1 Compromised Runner key.** The Runner signs its own tokens for any tenant, so a stolen key can add items to any active run's graph-named queues, up to 500 per run and the backlog cap, at depth limits. Bounded by QD-C04, C10, C11; visible in the audit (reported host). Same class as R-W3; the fix is key custody, not this chunk.
- **QD-R2 Prompt injection through row values.** Content reaches performer agents as data; what an agent does with it is governed by the agent contract and tool permissions. `source:"run"` and `untrusted:true` are labels, not defences.
- **QD-R3 Queues are not environment-scoped.** Safe while one database serves one environment (runs only start from the served environment's promoted version). If one database ever serves several environments, a non-production run feeds the production performer. Re-review before that deployment shape.
- **QD-R4 Redaction is pattern-based.** A result can still carry personal data (bank details, names) that the redaction filter does not recognise; it is shown to everyone who can see the queue (project members). Authors decide what a result holds; the help page says so.
- **QD-R5 Read with content.** `IncludeContent` puts other runs' item content (email bodies included) into the summary run's history and output, visible to that workflow's run viewers in the same project, and later into an emailed report (step 14 must be reviewed for recipients).
- **QD-R6 Re-run of a dispatcher** is a new run id and adds the items again. Business-level dedupe is `Reference` (for example the invoice number); the help page recommends it.
- **QD-R7 Backlog is per queue, not per tenant.** A tenant with many queues can hold many backlogs; run starts stay bounded by the tenant quotas (QC9).
- **QD-R8 Reference existence oracle** inside one project (`QUEUE_REFERENCE_EXISTS`). Accepted: the caller is the project's own reviewed workflow.

## 6. Implementation record (Backend Dev, 2026-11-28; Security Engineer acceptance review pending)

Every amendment is built and tested on OwnerTest (fixed tenants only). Where the build differs from the wording above, the difference is listed.

| Amendment | Built | Proof |
|---|---|---|
| QD-A01 graph check | `RunQueueDispatchService` loads the run's pinned version through `SqlRunQueueScopeReader` and requires a node of the right type, with the node id of the key (add) or the body's `nodeId` (read), whose pinned `QueueId` equals the body's; reason `NODE_NOT_IN_GRAPH` | host tests: queue not named by the step, node of the other type, unknown node: identical 404 |
| QD-A02 DB backstop | migration 0075: `DENY INSERT, UPDATE, DELETE ON SCHEMA::queues TO runner_restrictions`; `QueueDispatchArchitectureTests` (no Runner project references `QueuesService.Application/Infrastructure` or `QueueConsumer.*`; no Runner source names a `queues.` table) | `Migration_GrantsTheCodesToTheRunnerOnly_AndDeniesRunnerWrites`, architecture tests |
| QD-A03 reference clash | own store (`SqlRunQueueDispatchStore`), `IQueueWriter.AddItemAsync` not used; lookup of `(queue, run, key)` first: same content, reference and batch id is a replay, different is 409 `QUEUE_KEY_REUSED`; any other unique violation is 409 `QUEUE_REFERENCE_EXISTS` with no item id | host tests |
| QD-A04 caps | count and insert in one transaction under `sp_getapplock` (`queue-add-run:<runId>` then `queue-add-queue:<queueId>`); depth 16, duplicate names refused, content stored re-serialised; reference and batch id refuse control, bidi and zero-width characters; unknown members 422; body limits 128 KiB and 4 KiB | boundary tests under parallel calls, shape tests |
| QD-A05 self-feed and depth | migration column `DispatchDepth`; caller depth read through `queues.QueueItemRuns`; `QUEUE_SELF_FEED`, `QUEUE_DISPATCH_DEPTH` (maximum 2, lower-only option) | `Add_SelfFeedAndDispatchDepth_AreEnforced` |
| QD-A06 provenance | `QueueRunInput` item block gains `source`, `addedByRunId`, `batchId` from columns (claim SQL now returns them) | consumer rule tests; the pattern test over the real consumer |
| QD-A07 result key | `terminal` `Result` outputs `{ "queueItemResult": {...} }`; `QueueResultReader` reads only that member, depth 8, 16 KiB, redaction of every value and key, control and bidi stripped, `resultError` markers | consumer rule tests; pattern test (an agent's `result` is never stored) |
| QD-A08 fresh status | the scope reader reads run status on every call; nothing cached | code review; ended-run tests |
| QD-A09 audit | granted add written by a callback inside the insert's transaction (failure rolls back, 503); replay and denials best effort; read Granted required before the answer; attributes as listed in QD-C17 | audit tests, `Add_WhenTheRequiredAuditWriteFails_Is503_AndNothingIsAdded` |
| QD-A10 promotion | `PromotionGraphValidator`: `QueueId` well formed (`QUEUE_ID_INVALID`) and a queue of the workflow's project (`QUEUE_NOT_IN_PROJECT`, required: no lookup result means refused); neither step is in `SubWorkflowAllowedNodeTypes` | `QueueStepPromotionRulesTests`, architecture test |

Differences and additions to review:
- **Step key.** The brief builds `<nodeId>#<iteration path>` (for example `add1#3.2`). The orchestrator does not pass an iteration path to an activity, and adding one would change the orchestration. The key is `<nodeId>#<NodeVisitCount>` instead: the visit count is recorded in the activity input by the orchestrator, rises on every visit of the node (every For Each iteration, nested loops included) and is the same on a retry or a replay of one execution, so the properties the control needs (deterministic, one key per execution) hold with no orchestration change.
- **`IRunProjectValidator`.** The existing Queues `IProjectValidator` adapter also asks whether the caller is a project member, which is a question about a person and fails for a service principal (no caller). A new port, implemented over `IProjectReader` only, answers "does the run's project exist for the token's tenant".
- **New code `QUEUE_READ_TOO_MANY`** for the Read step's `IfMoreItems = fail`; the brief named no code for that case.
- **Audit node id** is the typed `NodeId` column, not an attribute.
- **Studio.** The parity test requires a Studio definition for every server node type, so Studio has two minimal registry entries (retry keys only, one blocking issue) until the editors land. This is the only Console code.
- **Caps under concurrency** are exact among run adds (they take the locks); the Console's Add item and email intake do not take them, so the backlog count can pass the cap by the number of concurrent non-run adds.
