# Queue dispatch: dispatcher, performer and summary workflows

<!-- File: queue-dispatch.md. Guide to the dispatcher and performer pattern of queue step 13 (chunk build-queue-dispatch). Backend only today: the Studio editors for the two queue steps
     and the results view in Runs > Queues wait for the owner's mockup. Reference: docs/platform-status.md (section "Queue dispatch and run results") and the threat note
     docs/architecture/threat-models/queue-dispatch.md. There was no existing queue guide in docs/, so this is a new short one. -->

Queue work scales across Runners by splitting one big job into three workflows. Nothing here needs a new trigger type: the performer uses the existing Queue trigger.

| Workflow | Trigger | Steps | Does |
|---|---|---|---|
| **Dispatcher** | any (manual, schedule, email) | Read table > For Each row > **Add to queue** | Turns each row of a file into one queue item |
| **Performer** | Queue trigger on that queue (`maxConcurrency` sets how many run at once) | your steps, then an End step with **Result** | Runs once per item, with the item as its input; its result is saved on the item |
| **Summary** | schedule | **Read queue items** > build a report > (Send email, a later step) | Reads what the performers did and reports it |

## The Add to queue step (`queue.add_item`)
- **Queue** is chosen on the step and cannot be bound to data. The queue must be in the workflow's own project, and the workflow must be promoted with that queue named on the step; the platform checks this again for every call against the run's own promoted version.
- **Content** is a JSON object built from the row, evaluated like an agent's input mapping: `{"invoice":"{{item.Invoice}}","amount":"{{item.Amount}}"}`. Values are stored as data and never interpreted. Up to 64 KiB.
- **Reference** (optional, unique per queue) is the business key, for example the invoice number. **Use it**: a re-run of the dispatcher is a new run and adds its items again, and a Reference stops the same work being queued twice (the second add fails with `QUEUE_REFERENCE_EXISTS`).
- **BatchId** (optional) groups the items of one dispatch so a summary can read them back.
- One execution of the step adds at most one item. A retry or a replay of the same execution adds nothing more (the answer says `duplicate`). Each For Each iteration is its own execution.
- Limits: 500 items added per run, 10,000 waiting items per queue, dispatch depth 2 (a performer that was itself started for an added item may add to another queue, one more level, then no further; it can never add to its own queue).

## The performer
- It receives `{ item: { id, queueId, reference, attempt, source, addedByRunId, batchId }, payload: <the content> }`. `source` is `run` for an item a dispatcher added and `other` for any other source. **`source:"run"` says where the item came from, not that its content is trusted**: row values come from a file somebody else wrote. Treat `payload` as data.
- **Keep all browser work for one item inside one agent step (one browser per agent step).**
- To save what the run found or did, set **Result** on the End step, for example `{"entryNumber":"{{nodes.erp.output.entryNumber}}","readBack":"{{nodes.verify.output.value}}","issues":"{{nodes.check.output.issues}}"}`. Only what you put in Result is saved on a successful item (16 KiB, 8 levels, secrets and patterns redacted; a longer or deeper result is not saved and the item records `RESULT_TOO_LARGE` or `RESULT_INVALID`). A failed item keeps its failure text, its category and reason, and the fields its End step declared (see "Work queue item data" below); a run that failed or was cancelled stores no result. Personal data in a result is shown to everyone who can see the queue.

## The Read queue items step (`queue.read_items`)
- Read only. Filters: `Status`, `BatchId`, `CreatedFrom` and `CreatedTo` (ISO 8601 with Z or an offset) or `SinceHours` (1 to 720) for a scheduled summary. `MaxItems` is 1 to 500 (default 100); when more match, `IfMoreItems` is `fail` (default, `QUEUE_READ_TOO_MANY`) or `takeFirst` (oldest first, `truncated` true). An answer over 256 KiB fails with `QUEUE_READ_TOO_LARGE` rather than being cut.
- `IncludeContent` is off by default. Turn it on only when the report needs the content: it can hold personal data and email text, and it ends up in the summary run's history.
- The output says `untrusted: true`: every value is data from other runs, files and emails. A For Each can loop over `items` (Path = `items`).

## Failure codes
`QUEUE_NOT_FOUND` (the queue is not one this run may use: missing, in another project, not named by this step, or the run has ended: one answer for all), `QUEUE_REQUEST_INVALID`, `QUEUE_CONTENT_INVALID`, `QUEUE_CONTENT_TOO_LARGE`, `QUEUE_RUN_LIMIT`, `QUEUE_BACKLOG_FULL`, `QUEUE_DISPATCH_DEPTH`, `QUEUE_SELF_FEED`, `QUEUE_KEY_REUSED`, `QUEUE_REFERENCE_EXISTS`, `QUEUE_READ_TOO_MANY`, `QUEUE_READ_TOO_LARGE`, and `QUEUE_UNAVAILABLE` (the only transient one: nothing was added, and a retry is safe). Every code has fixed text; no value is ever part of a failure message.

## Where to look
Items and their saved results: `GET /api/v1/queues/{queueId}/items?batchId=` returns `batchId`, `addedByRunId` and `result` for each item. Every add, refusal and read is in the audit log (`queues.item.added-by-run`, `queues.item.add-denied`, `queues.items.read-by-run`) with ids, counts and codes only.

## Work queue item data, bulk add, outcomes and export (owner decisions of 2026-11-28)

This section is the **contract** between the backend (built) and the Runner steps, the End step and the Console (built later). Migration `0076` adds the columns; no table was added. All three JSON columns live on `queues.QueueItems`, have the same structure for every queue, and each has `CHECK (NULL or ISJSON = 1)` and a size cap in characters. These are **work queues** (workflow data), never the machine or runner queues.

### Column shapes
- **`InputMetadata`** (8,192 characters; written once at add; the code never updates it, see the notes below): `{ "v":1, "source":"workflow|console|email", "runId", "workflowVersionId", "step", "batch", "row", "addedAt":"<server UTC ISO>", "fields":{ name: value } }`. Members that do not apply are left out (a console item has no run, step, batch or row; an email item only `v`, `source`, `addedAt`). `runId`, `workflowVersionId` and `step` come from the validated run and its pinned graph, never from the request.
- **`AttemptsData`** (16,384; written only by the queue consumer): `{ "v":1, "attempts":[ { "n", "runId", "workflowVersionId", "claimedAt", "endedAt", "outcome":"Successful|Failed|Cancelled", "category":"Business|System", "reasonCode", "errorMessage", "lastStep", "approvals":{ "count", "waitSeconds" }, "truncated"? } ], "summary":{ "attempts", "waitSeconds", "handlingSeconds", "neededPerson", "category"?, "reasonCode"? }, "dropped"? }`. An entry is added when a run is started for the claimed item and completed when the run ends. `waitSeconds` is creation to the first claim, `handlingSeconds` the sum of ended minus claimed, `neededPerson` is true once any attempt raised an approval; `summary.category` and `summary.reasonCode` are those of the latest ended attempt (what the list filters on). When the text would pass 16 KB the oldest messages go first (the entry gets `truncated`), then the oldest entries (counted in `dropped`); the item is never failed for size.
- **`OutputData`** (16,384; replaced by each attempt, written on success **and** failure): `{ "v":1, "outcome":"Successful|Failed|Cancelled", "result"?:{..}, "resultError"?:"RESULT_TOO_LARGE|RESULT_INVALID", "fields"?:{..}, "fieldsError"?:"FIELDS_INVALID|FIELDS_TOO_LARGE" }`. `result` and `fields` are the only parts a workflow sets. When the assembled text is over the cap the fields are dropped first (`FIELDS_TOO_LARGE`), then the result (`RESULT_TOO_LARGE`). Before 0076 a successful item held `{"runId","attempt","result"?,"resultError"?}`; the migration rewrote every such row into the new shape (`runId` and `attempt` dropped, `outcome` from the item's status; a non-JSON row became `resultError: RESULT_INVALID`; a row over the cap `RESULT_TOO_LARGE`). Readers (the item API, the Read work queue items step, the email view) read `result` and `resultError` at the root as before.

### Reporting fields (input and output)
At most 30 per item. Name `^[A-Za-z0-9_]{1,64}$`, unique (case-insensitive). Types: **text** (a JSON string, at most 400 characters), **number** (a finite JSON number), **date** (a JSON string, `yyyy-MM-dd` or a UTC ISO date-time ending in `Z`), **boolean**. On the Platform API routes a field is `{ "name", "type":"text|number|date|boolean", "value" }`. A wrong type is refused 422 `QUEUE_FIELD_INVALID` naming only the field (`field`) and, in a bulk call, the `row`; never the value. A name that is itself unsafe is refused without echoing it. Text values pass the shared run-text redaction and have control, bidi and zero-width characters removed.

### `POST /internal/v1/runs/{runId}/queue-items` (single add, unchanged except)
The body gains the optional `fields:[{name,type,value}]`. The item gets InputMetadata `{source:"workflow", runId, workflowVersionId, step, batch, addedAt, fields}`.

### `POST /internal/v1/runs/{runId}/queue-items/bulk` (one item per row of a list)
Permission `svc.queues.add-from-run` (Runner only), the same scope helper as the single route (token tenant, fresh run status, the run's project, **the run's pinned graph must hold a `queue.add_item` step with this id that names this queue**), the same identical empty **404** for every unreachable case.

```json
{ "queueId": "<guid>", "nodeKey": "<nodeId>#<visit>", "batchId": "optional",
  "onDuplicate": "skip | fail   (default skip)",
  "reportingFields": [ { "name": "region", "type": "text", "value": "EMEA" } ],
  "items": [ { "row": 1, "content": { }, "reference": "optional", "fields": [ { "name": "amount", "type": "number", "value": 12.5 } ] } ] }
```
- Body limit **8 MiB** (413 above it, before parsing). 1 to **500** rows, which is also the per-run cap (counted exactly under the run and queue application locks, together with single adds: `QUEUE_RUN_LIMIT`, 422). Each `content` is a JSON object of at most 64 KiB (`content_too_large`). Unknown members are refused (422 `QUEUE_REQUEST_INVALID`). `nodeKey` must be at most 288 characters.
- **All rows are validated first**; the first bad row is refused 422 with `{ code:"QUEUE_ROW_INVALID", title, row, rule }`, `rule` being one of `empty`, `too_many_rows`, `row` (negative or repeated number), `reference`, `content`, `content_too_large`; a field problem is `{ code:"QUEUE_FIELD_INVALID", row?, field? }`. Then **all rows are inserted in ONE transaction**: all or nothing.
- **Idempotency key per row** is `AddedByNodeKey = "<nodeKey>/r<row>"` (unique with the run and queue). A replay (same run, step visit and rows) finds the rows already present and returns them: same content, reference and batch, else **409 `QUEUE_KEY_REUSED`** and nothing changes. Rows skipped the first time stay skipped (a clash is re-evaluated against the same other row).
- **Reference clashes**: a row whose `reference` is held by **another** item of the queue, or repeated by an earlier row of the same call. `skip`: the row is skipped and counted; `fail`: the whole call is **409 `QUEUE_REFERENCE_EXISTS`** and nothing is added.
- **201** `{ "added":n, "skipped":n, "duplicate":false, "itemIds":[ guid, ... ] }`; **200** with `"duplicate":true` for an exact replay (`added` is then the number of rows present, so the answer equals the first one). `itemIds` are the added or existing rows in row order; skipped rows have none. Other codes as the single route: 409, 422, 429 (`QUEUE_BACKLOG_FULL`), 503 (`QUEUE_UNAVAILABLE`, nothing was added, safe to retry).
- Audit: one `queues.items.bulk-added-by-run` record per call (counts only), written inside the insert transaction (required); a replay writes a best-effort duplicate record; a refusal writes `queues.item.add-denied` with the requested row count.

### The performer's terminal output (what the End step must produce)
The consumer reads **only** these three members of the last node's output (the run output's `outputPayloadJson`) and nothing else, **and only when the sentinel `"queueDeclared": true` is present**. The End step writes the sentinel whenever it declares any of the three members; a carried-forward output of an earlier node (an agent or tool output that happens to use these member names) has no sentinel, so it can never forge a result, fields or a Business failure. A run that started before the sentinel existed has the old shape without it and simply yields no result, no fields and, when it ended Failed, the default Business code `BUSINESS_FAILED`.
```json
{ "queueDeclared": true,
  "queueItemResult": { },
  "queueItemFields": { "invoice": "INV-7", "amount": 12.5, "late": true },
  "queueFailure": { "reasonCode": "TOTAL_MISMATCH", "errorMessage": "Total does not match the order" } }
```
`queueItemResult`: an object, depth 8, 16 KiB, redacted (unchanged rules). `queueItemFields`: a **flat** object, at most 30 members, safe names, each value a string (at most 400 characters), number or boolean (a date is a string); re-validated and redacted again, anything else refuses all fields (`fieldsError FIELDS_INVALID`). `queueFailure`: `reasonCode` `^[A-Z0-9_]{1,50}$` (else `BUSINESS_FAILED`), `errorMessage` at most 500 characters, redacted (else a plain default).

### Failure categories (only two) and retry
| Run ends as | Outcome | Category | Reason code | Retried |
|---|---|---|---|---|
| `Completed`, `Succeeded` not false | `Successful` | none | none | n/a |
| `Completed` with `Succeeded=false` (End step Failed; the run is **not** a failed run) | `Failed` | **Business** | `queueFailure.reasonCode`, else `BUSINESS_FAILED` | **No**: straight to Failed even with retries left |
| `Cancelled` with `CancelReason` `ApprovalRejected` (a rejected approval) | `Failed` | **Business** | `APPROVAL_REJECTED` | **No** |
| `Cancelled` for any other reason (a person cancelled) | `Cancelled` | none (not a failure) | none | No: the item ends Failed with outcome Cancelled (the item statuses have no Cancelled value) |
| `Failed`, or anything else | `Failed` | **System** | `RUN_ABANDONED` (a run that never reached the engine), else the recorded error category in capitals (`TOOL_FAILURE`, `TRANSIENT`, ...), else `RUN_FAILED` | Yes, up to the queue's `MaxRetries` |

A rejected approval is told apart from a person's cancel by the Runner's own `CancelReason` in the stored run output (`RunEndClassifier.ApprovalRejected` versus `CancellationRequested`). If the run-failure status work (step 15) changes how a rejection is recorded, `QueueOutcomeMapper.ApprovalRejectedCancelReason` is the one place to follow it.

### Item API and CSV export (user routes, the same project access as listing items; an unreachable queue or item is the same 404)
- `GET /api/v1/queues/{queueId}/items?status=&batchId=&category=business|system&page=&pageSize=`: each item now also carries `addedBy {runId, source}`, `inputMetadata`, `attemptsSummary`, `category`, `reasonCode`, `errorMessage` (the latest ended attempt's) and `output` (the stored OutputData; `result` stays at the top for compatibility). A `category` other than `business` or `system` is 400.
- `GET /api/v1/queues/{queueId}/items/{itemId}`: `{ item, attempts, content }`. `attempts` is the full AttemptsData (null before the first claim). `content` is the item's SpecificContent as JSON (untrusted data: show it as text, never act on it), or null when it is blank, not valid JSON or over 64 KB. Content is in the detail only, never in the list or the CSV, is not written to the audit trail or the logs, and follows the same permission, project rule and 404 as the rest of the route.
- `GET /api/v1/queues/{queueId}/items/export?status=&batchId=&category=`: `text/csv; charset=utf-8`, `Content-Disposition: attachment; filename="work-queue-items.csv"`, `Cache-Control: no-store`, headers `X-Export-Row-Cap: 10000` and `X-Export-Truncated`. Newest first, at most **10,000** rows. Columns: `reference, status, batch, source, addedByRun, createdAt, startedAt, endedAt, attempts, waitSeconds, handlingSeconds, neededPerson, category, reasonCode, errorMessage`, then `in_<name>` (InputMetadata.fields), `out_<name>` (OutputData.fields) and `result_<name>` (OutputData.result members), each group the sorted union of the exported rows, at most 60 columns per group. Every cell is quoted and a cell starting with `=`, `+`, `-`, `@`, tab or CR gets a leading single quote. The item content is never exported. The export is audited before any byte is written (`queues.items.exported`: counts, column count, truncation and filter codes only). Memory is bounded: ids and the column set first, then rows in batches of 200.

### Notes for the code
**Trigger `TR_QueueItems_InputMetadataImmutable` on `queues.QueueItems` (migration 0077, owner decision 2026-11-29).** The database refuses any change to `InputMetadata` after the item is added (an AFTER UPDATE trigger, error 51076; setting it from NULL, rewriting identical text and updating other columns stay allowed). Migration 0076 had dropped an earlier version because SQL Server refuses `UPDATE ... OUTPUT` (without `INTO`) on a table that has a trigger (error 334). Every such statement in the repo now uses `OUTPUT ... INTO` a table variable, and a source-scanning test fails on any that does not, so the trigger is back.

Write-once `InputMetadata` is also enforced in code:
- Only the INSERT paths write it (run single add, run bulk add, Console add, email intake). No UPDATE statement names it.
- The EF mapping sets `InputMetadata` to `PropertySaveBehavior.Ignore` after save, so `SaveChanges` never writes it again.
- A source-scanning unit test (`QueueItemInputMetadataWriteOnceSourceTests`) fails if any `.cs` file under `src/` that issues an UPDATE on `queues.QueueItems` names `InputMetadata`. An integration test shows an item's `InputMetadata` is byte-identical after a status change and after an EF update that tries to change it.

The claim and sweep statements `OUTPUT ... INTO` a table variable and then `SELECT` it, which the trigger requires. Any new `UPDATE ... OUTPUT` on `queues.QueueItems` must do the same (`QueueItemInputMetadataWriteOnceSourceTests.EveryOutputOnQueueItemsFiles_UsesInto` enforces it). The database test `QueueItemInputMetadataTriggerTests` runs when the trigger exists in the connected database and is skipped with a message when it does not.

## Redaction of queue item data

Queue item data (the result, reporting fields and input fields, the output data, and the CSV export) keeps personal data such as email addresses exactly as written. Anyone who can reach the project (project members and tenant Admins) sees it in the item detail and in the CSV export. The item's Content field was never redacted. Secrets are masked by known shapes: bearer and basic credentials, JWTs, provider API keys, secret-named key=value assignments and URL parameters, URL passwords, and 13 to 16 digit card-like numbers. There is no general detector for long random strings, so an unlabelled key typed into an item stays visible. The owner accepted this for the demo. Security Engineer verdict: approved after fixing URL-password masking (commit 367ba4a0). Logs, telemetry, prompts, the audit trail and run detail still use the full redaction filter. Known limit: a URL password written without a scheme (user:password@host) is not recognised by the URL rule and is only caught when it matches another pattern.

Follow-ups: a per-queue "mask personal data" setting and a retention rule before production; treat CSV exports as personal data; if a workflow feeds item data into prompts, verify the LLM gateway masks outgoing prompt text.

## Node properties of the work queue steps (the Runner contract; owner decisions of 2026-11-28)

User-facing names: **Add to work queue** (`queue.add_item`), **Read work queue items** (`queue.read_items`) and, on the End step (`terminal`), **Result for the work queue item** and **Reporting fields**. These are the work queues of a workflow's data, never the machine or runner queues. The property names below are exactly the keys in the node type descriptors (`NodeTypeDescriptorCatalog`), which Workflow Studio must match.

### Add to work queue (`queue.add_item`)
| Property | Bindable | Rule |
|---|---|---|
| `QueueId` | no (pinned) | GUID of a work queue of the workflow's own project. The Studio picker lists only that project's queues, by name; a saved id that is not in the project is refused at promotion (`QUEUE_NOT_IN_PROJECT`: "The saved work queue isn't in this project. Choose a work queue of this project before promoting.") |
| `Mode` | no | `single` (default) or `bulk` |
| `Rows` | yes | Bulk only, required there: a binding to a list of objects, for example `{{nodes.read_attachment.output.rows}}`. Missing, not a list or empty fails with `QUEUE_BULK_ROWS_MISSING` |
| `Content` | yes (a JSON mapping) | Required in both modes. In bulk it is evaluated once per row with `{{item.X}}` bound to the row (the same binding a For Each uses) and `{{item._row}}` the row's own `_row` number when it has one (a Read table row has), else its 1-based position |
| `Reference` | yes | Optional; per row in bulk |
| `BatchId` | yes | Optional |
| `OnDuplicate` | no | Bulk only: `skip` (default) leaves a row out when its reference is already used (counted in `skipped`); `fail` stops the step and adds nothing (`QUEUE_REFERENCE_EXISTS`) |
| `MaxRows` | no | Bulk only: 1 to 500 (default 500). More rows fails with "Bulk: the list has N rows, more than Max rows (M). Nothing was added." |
| `ReportingFields` | yes (the `value` members) | Optional JSON list of `{ "name", "value", "type" }`, at most 30, `type` is `text` (up to 400 characters), `number`, `date` or `boolean`, names `^[A-Za-z0-9_]+$` |

How a bulk step runs: the orchestrator's pure binding step (`NodeBindings.TryResolveForNode`, through `QueueBulkBinding`) evaluates every row, so the step stays replay-safe and the orchestration is unchanged. The executor then checks every row (content is a JSON object within 64 KiB, the reference passes the label rule, every reporting field has its type) **before** the one call to `POST /internal/v1/runs/{runId}/queue-items/bulk`, with `nodeKey = <nodeId>#<visit>`. A bad row fails the step with a stable code and plain text that names the row **position** and the **field name**, never a value: for example `QUEUE_ROW_INVALID: Bulk: row 37 has no value for "invoice". Nothing was added.` or `QUEUE_FIELD_INVALID: Bulk: row 2: the reporting field "amount" has the wrong type or is too long. Nothing was added.` The row number is the position in the list (what the server keys idempotency on). Text values pass the shared run-text redaction in the Runner and again on the server.

Output: single `{ itemId, duplicate, queueId, batchId, reference }`; bulk `{ added, skipped, itemIds, duplicate, queueId, batchId }`. A replay of the same step visit adds no new rows and answers `duplicate: true` with the same ids.

Runner-only failure codes (fixed texts say "work queue"): `QUEUE_BULK_ROWS_MISSING`, `QUEUE_BULK_TOO_MANY_ROWS`, `QUEUE_BULK_TOO_LARGE` (the evaluated rows are over 2 MiB). The server codes (`QUEUE_ROW_INVALID`, `QUEUE_FIELD_INVALID`, `QUEUE_REFERENCE_EXISTS`, `QUEUE_KEY_REUSED`, `QUEUE_RUN_LIMIT`, `QUEUE_BACKLOG_FULL`, `QUEUE_NOT_FOUND`, `QUEUE_UNAVAILABLE`) map to the same codes with their fixed text; only `QUEUE_UNAVAILABLE` is transient.

### Read work queue items (`queue.read_items`)
Unchanged properties. Each item in the output now follows the three JSON columns: `itemId, reference, batchId, status, retryCount, createdAt, startedAt, endedAt, error, result, resultError, fields, outcome, category, reasonCode, errorMessage, source, addedByRunId, inputFields` (and `content` only when `IncludeContent` is true). `untrusted: true`, the item cap and the 256 KiB cap are unchanged.

### End step (`terminal`)
| Property | Bindable | Rule |
|---|---|---|
| `Outcome` | no | `Succeeded` (default) or `Failed` |
| `Result` | yes (a JSON mapping) | "Result for the work queue item"; produced for a Succeeded **and** a Failed end |
| `ReportingFields` | yes (the `value` members) | Same list and typing as above; produced for both outcomes |
| `ReasonCode` | no | `^[A-Z0-9_]{1,50}$`, only meaningful when `Outcome` is `Failed` (a bad code fails the step); default `BUSINESS_FAILED` when only a message is set |
| `ErrorMessage` | yes (text) | Only meaningful when `Outcome` is `Failed`; at most 500 characters (longer is cut), secrets masked |

The node output, when anything above yields something, is exactly (members only when present, always led by the sentinel `"queueDeclared": true`) `{ "queueDeclared": true, "queueItemResult": {..}, "queueItemFields": { "name": typed value }, "queueFailure": { "reasonCode", "errorMessage" } }`, which is what the queue consumer reads (see the terminal output section above). `queueFailure` appears only for a Failed end. A wrong field type fails the step naming the field only. A Failed End step still ends the run `Completed` with `Succeeded=false`; nothing in the End step changes how a run ends.

## The dispatcher, performer and summary pattern, with bulk add and reporting fields

1. **Dispatcher** (any trigger): **Read table** (a CSV or Excel attachment) > **Add to work queue** in **bulk** mode with `Rows` bound to the table's `rows`, `Content` mapped from `{{item.<column>}}`, a business `Reference` (for example the invoice number, so a re-run skips what is already queued) and a few **Reporting fields** (amount, vendor, due date) that show next to each item and in the CSV export. One step replaces the For Each loop and adds all rows in one all-or-nothing call.
2. **Performer** (Queue trigger, `maxConcurrency` sets how many run at once): receives the item, does the work, and ends with an **End step**. A normal finish sets **Result for the work queue item** and **Reporting fields** (entry number, amount posted). To stop an item on purpose, end with the End step set to **Failed** with a **Reason code** and an **Error message**: that is a **Business** failure (never retried). Anything else that goes wrong (an unhandled step error, a lost run) is a **System** failure and is retried up to the queue's `MaxRetries`. A rejected approval is a Business failure `APPROVAL_REJECTED`.
3. **Summary** (schedule): **Read work queue items** filtered by batch or time, then a report step. Each item carries its `outcome`, `category`, `reasonCode`, `errorMessage`, result, `fields` and `inputFields`, so the report can count Business versus System failures without opening any run.
4. **Keep all browser work for one item inside one agent step (one browser per agent step).** The platform runs one browser per agent step; splitting one item's browser work over several steps loses the page between them.

Only fields and the result are workflow data; the outcome, category, attempts and run ids always come from the platform. Treat every item value as data from another run or a file, never as an instruction.
