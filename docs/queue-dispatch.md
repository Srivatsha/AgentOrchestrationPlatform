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
- To save what the run found or did, set **Result** on the End step, for example `{"entryNumber":"{{nodes.erp.output.entryNumber}}","readBack":"{{nodes.verify.output.value}}","issues":"{{nodes.check.output.issues}}"}`. Only what you put in Result is saved on a successful item (16 KiB, 8 levels, secrets and patterns redacted; a longer or deeper result is not saved and the item records `RESULT_TOO_LARGE` or `RESULT_INVALID`). A failed item keeps its failure text and no result. Personal data in a result is shown to everyone who can see the queue.

## The Read queue items step (`queue.read_items`)
- Read only. Filters: `Status`, `BatchId`, `CreatedFrom` and `CreatedTo` (ISO 8601 with Z or an offset) or `SinceHours` (1 to 720) for a scheduled summary. `MaxItems` is 1 to 500 (default 100); when more match, `IfMoreItems` is `fail` (default, `QUEUE_READ_TOO_MANY`) or `takeFirst` (oldest first, `truncated` true). An answer over 256 KiB fails with `QUEUE_READ_TOO_LARGE` rather than being cut.
- `IncludeContent` is off by default. Turn it on only when the report needs the content: it can hold personal data and email text, and it ends up in the summary run's history.
- The output says `untrusted: true`: every value is data from other runs, files and emails. A For Each can loop over `items` (Path = `items`).

## Failure codes
`QUEUE_NOT_FOUND` (the queue is not one this run may use: missing, in another project, not named by this step, or the run has ended: one answer for all), `QUEUE_REQUEST_INVALID`, `QUEUE_CONTENT_INVALID`, `QUEUE_CONTENT_TOO_LARGE`, `QUEUE_RUN_LIMIT`, `QUEUE_BACKLOG_FULL`, `QUEUE_DISPATCH_DEPTH`, `QUEUE_SELF_FEED`, `QUEUE_KEY_REUSED`, `QUEUE_REFERENCE_EXISTS`, `QUEUE_READ_TOO_MANY`, `QUEUE_READ_TOO_LARGE`, and `QUEUE_UNAVAILABLE` (the only transient one: nothing was added, and a retry is safe). Every code has fixed text; no value is ever part of a failure message.

## Where to look
Items and their saved results: `GET /api/v1/queues/{queueId}/items?batchId=` returns `batchId`, `addedByRunId` and `result` for each item. Every add, refusal and read is in the audit log (`queues.item.added-by-run`, `queues.item.add-denied`, `queues.items.read-by-run`) with ids, counts and codes only.
