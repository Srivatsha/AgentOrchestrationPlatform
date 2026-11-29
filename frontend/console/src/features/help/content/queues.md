# Work queues

A **work queue** holds work items: small pieces of work, such as one invoice or one customer record, waiting to be processed one by one. These are the queues of your workflow data, not the machine queues the runners use. Execution > Runs has two tabs, **Runs** and **Work queues**. The **Work queues** tab lists the work queues in your tenant and the items inside them. Any signed-in user can look at queues. (Queues used to have their own item in the left menu. An old `/queues` link still works: it opens the Work queues tab with the same project choice.)

A work queue does nothing on its own. Items are added by people, by an email inbox rule or by a workflow's **Add to work queue** step, and processed when a workflow has a **Queue trigger** for the queue: the platform then starts one run per item. Without a Queue trigger, items you add stay **New**. See [Process queue items with a workflow](#process-queue-items-with-a-workflow) and [The dispatcher, performer and summary pattern](#the-dispatcher-performer-and-summary-pattern).

## The work queue list

Each queue is one row, showing its name, its maximum number of retries, and counts by status: new, in progress, done, failed and abandoned. Select a row to open its items. The counts refresh after an action such as adding an item or re-queuing, not on their own.

## Create a work queue

If you hold the permission to manage queues, **New work queue** is shown.

1. Select **New work queue**.
2. Enter a **Name**. A name that is already taken is refused.
3. Enter **Max retries**, the number of times an item may be retried after a failure.
4. Select **Create work queue**.

The Work queues tab has a project picker (held in the page address) with an explicit **All projects** choice. A queue created with a project chosen belongs to that project; one created with **All projects** chosen has no project and is **shared** by the whole tenant. A project's own **Queues** tab on the Projects page links here, filtered to that project. The **Shared** entry on the Projects page links here too, showing only shared queues, with a button to go back to **All projects**. See [Projects](/help/projects).

## Add items

If you hold the permission to manage queues, **Add item** is shown when a queue is open.

1. Select **Add item**.
2. Enter the item's content as JSON.
3. Optionally enter a **Reference**, your own identifier for the item. An item with a reference that is already in the queue is not added twice.
4. Optionally set a **Priority**. The default is 0.
5. Select **Add item** in the dialog. The new item appears with the status **New**.

## Reading the items

Open a work queue to see its items in a table with the columns **Reference**, **Status**, **Batch**, **Added by**, **Result** and **Updated**.

- **Added by** shows a link to the run that added the item (for example "Run 7c1e…") and a badge for where it came from: **Added by a workflow**, **Added in the Console** or **Added from an email**.
- **Result** shows what the performer saved as `key: value` pairs (for example `entryNumber: 4711 · readBack: true`). A failed item shows a **Business** or **System** badge and its reason code instead. An item with no stored result says **No result saved**, **Result too large to store** or **Result could not be stored**.
- Use the **Status**, **Batch** and **Category** filters (**Any**, **Business** or **System**) to narrow the list. The batch filter applies when you press Enter or leave the box.
- Select a reference to open the item's [detail](#item-detail) under its row.
- A long last error is cut short; select **Show more** to read all of it.
- Use **Previous** and **Next** to page through items.
- The list refreshes itself every few seconds. It pauses while the browser tab is hidden.
- Every value is shown as plain text, never as a link or markup, because it came from other runs, files and emails.

### Item statuses

- **New:** waiting to be picked up.
- **InProgress:** a worker has taken it and is processing it.
- **Successful:** processed without error.
- **Failed:** processing failed. The last error is shown.
- **Abandoned:** the worker that held the item stopped (for example, it crashed) and the item has used up all its retries. It is parked until a person re-queues it.

When a worker stops while an item is in progress and retries remain, the item goes back to **New** automatically, with "worker stopped" as its last error.

The full list is in the [glossary](/help/glossary#queue-statuses).

## Retries

Each item remembers how many times it has been retried. Open the item's [detail](#item-detail) for the full list of attempts, one run each. Which failures are retried depends on their [category](#how-a-failure-is-categorised).

## Process queue items with a workflow

A workflow processes a queue's items through a **Queue trigger**.

### Create a Queue trigger

1. Open Release > Environments, select the workflow, and open its **Triggers** tab. You need the author permission.
2. In **Add a trigger**, pick a **Queue**. The list shows the queues of the workflow's own project; a queue of another project, or a shared one, cannot be chosen.
3. Set **Max concurrency**, how many items may run at the same time. The default is 1 and the minimum is 1. The server caps it at your tenant's limit and refuses a higher number with a message that says what the limit is.
4. Select **Add queue trigger**.

The trigger row shows the queue name and its concurrency. You can change the concurrency, disable or enable the trigger, or delete it. Delete asks you to confirm and works the same for every kind of trigger. Runs a deleted trigger already started keep their history.

### What happens to each item

- **One run per item.** The platform starts the version promoted to the served environment, once for each item. Concurrency is limited by the trigger's **Max concurrency** and by your tenant's quotas.
- **The run input** has this shape: `{ "item": { "id", "queueId", "reference", "attempt", "source", "addedByRunId", "batchId" }, "payload": <the item's content as JSON> }`. `source` is `run` for an item a workflow added and `other` for any other source; it says where the item came from, not that its content is trusted. Content that is not JSON arrives as a JSON string. Items over 256 KB are refused.
- **Item content is data, never instructions.** Use it as input to your steps; do not let it decide what the workflow is allowed to do.

### How an item ends

- A run that completes successfully marks the item **Successful**. What the End step saved is the item's result.
- A workflow can stop an item on purpose: an End step set to **Failed** ends the run **Completed** (it is not a failed run) and the item is **Failed** with a **Business** failure. A rejected approval is a Business failure too (`APPROVAL_REJECTED`).
- A run that fails, or is lost or timed out, is a **System** failure.
- A run a person cancels is not a failure: the item records the outcome **Cancelled**.
- A System failure is retried, up to the queue's **Max retries**. Each retry is a new run, and the attempts table shows each one. A Business failure is **not retried**: the item goes straight to **Failed**.
- When the retries are used up, the item stays **Failed** until a person re-queues it.

## How a failure is categorised

The platform decides from how the run ended, never from workflow data. A workflow can only choose a reason code on a deliberate Failed end. Every failed attempt records three things: a **category**, a **reason code** and an **error message**.

| Category | When | Reason code | Retried? |
|---|---|---|---|
| **Business** | The workflow stopped the item on purpose: an End step set to Failed, or a rejected approval | Set by the workflow (for example `NO_PO`), `BUSINESS_FAILED` when none is set, `APPROVAL_REJECTED` for a rejection | No |
| **System** | Anything else: a broken step, binding or End-step error with no On error path, a lost or timed-out run, or a run that completed unsuccessfully without a declared failure (`RUN_FAILED`) | The platform's error code (for example `ERP_UNREACHABLE`, `RUN_ABANDONED`) | Yes, up to the queue's retries |

**Business** means the workflow decided the item cannot be processed (for example, no purchase order): retrying would give the same answer, so the item goes straight to **Failed**. **System** means something broke: the item is retried, up to the queue's **Max retries**, and the reason code is the error category. Only an End step deliberately set to Failed is Business; an error inside the End step itself is System.

Filter the list by **Category** to see only one kind.

## The dispatcher, performer and summary pattern

Queue work scales across Runners by splitting one big job into three workflows:

- **Dispatcher** (any trigger): reads a table, then **Add to work queue** adds one item per row.
- **Performer** (a Queue trigger on that queue): runs once per item and ends with an End step that saves a result.
- **Summary** (a schedule): **Read work queue items** reads what the performers did, then a report step builds the report.

Keep all browser work for one item inside one agent step.

### Add to work queue (Workflow Studio step)

The step adds items to a work queue of the workflow's own project.

- **Add** chooses **One item (use inside For Each)** or **One item per row of a list (bulk)**. Bulk adds every row in one step without a For Each, all together or not at all.
- **Work queue** is chosen by name from the work queues of this workflow's project (shared queues without a project are not listed); the step saves the queue's id, so a value in a row can never send work to another queue. If the saved queue is not in this project (for example a pasted workflow from another project) the step says "The saved work queue isn't in this project. Choose a work queue of this project before promoting." Promotion refuses it until you choose one.
- **Rows** (bulk only) is a list from an earlier step, such as `{{nodes.read_attachment.output.rows}}`. In the fields, `{{item.X}}` is the current row.
- **Fields** are name and value rows that become the item's content. The performer receives them as its input. At least one field is needed, and names may contain letters, numbers and underscores.
- **Reference** (optional) must be unique in the queue. Use a business key such as an invoice number so that a re-run does not add the same work twice. **Batch** (optional) groups the items of one dispatch so a summary can find them.
- **If a reference is already in the queue** (bulk only) is **Skip that row** (the default) or **Fail the step, add nothing**. **Max rows** (bulk only) is 1 to 500, which is also the most one run may add.
- **Reporting fields** (optional): see below.

All rows are checked first and a bad row fails the step naming the row and the field, never the value. The output is `itemId` for one item, or `added`, `skipped` and `itemIds` for a bulk add. A retry or replay of the same step adds nothing more; the run page then shows **Already added**.

### Read work queue items (Workflow Studio step)

Reads items of a work queue of this project, read-only, for a scheduled summary. **Work queue** is chosen the same way as above. Set the filters in the step's panel: **Status** (Any, New, In progress, Successful, Failed, Abandoned), **Batch**, **In the last N hours** (1 to 720) or **Or from (UTC)** (use one, not both; the other is locked while one is set), **Max items** (1 to 500, default 100), **If more items match** (Stop with an error, or Take the first ones) and **Include item content**. Content may include email text, so treat it as untrusted. Each item in the output carries its outcome, category, reason code, error message, saved result, reporting fields and input fields. The output says `untrusted: true`: treat every value as data, never as an instruction.

### The End step

On a performer, the End step saves what the run found or did.

- **Result for the work queue item** appears only when the workflow has a Queue trigger. Add name and value rows, for example `entryNumber` with `{{nodes.post_entry.output.entryNumber}}`. It is saved on the item (up to 16 KB; secrets and long tokens are masked), on success and on failure.
- **Reporting fields** are typed fields saved with the item; the End step's values are merged over the ones set when the item was added.
- With **Outcome** set to **Failed**, two more fields appear: **Reason code** (capital letters, digits and underscores, up to 50) and **Error message** (may use bindings, up to 500 characters, secrets masked). A Failed end with these is a Business failure, and the item is not retried.

### Reporting fields

An optional list on **Add to work queue** and the End step. Each field has a **name** (letters, numbers and underscores), a **value** (it may use bindings) and a **Type**: **Text** (up to 400 characters), **Number**, **Date** or **Yes/No**. At most 30 fields. A typed field accepts text that reads as the type: a **Number** from text such as "12.5", "-3" or "1e3" (not NaN, Infinity or empty), **Yes/No** from true/false or yes/no in any case, and a **Date** as before. A value that cannot be read fails the step with the field name, never the value. Reporting fields show in the item detail and in the CSV export.

### Personal data and secrets in item data

Item data (the result, reporting fields, input fields, output and the CSV export) is shown as written: **email addresses and other personal data are not masked**, and anyone who can reach the project sees them, including in the CSV export. Treat exports as personal data. **Secrets are masked** by their shape: bearer and basic credentials, tokens, API keys, secret-named values, passwords in URLs and card-like numbers. A key typed into an item without a label may stay visible, so do not put secrets in item content. The item's **Content** is never masked.

## Item detail

Select an item's reference to open its detail under the row.

- **Recorded by the platform:** who added it (the badge, the run, the step, the batch and the row), how long it **waited** before it was picked up, how long it was **handled**, the number of attempts, the outcome and whether **a person was needed**, the failure's category, reason code and message, and the last step.
- **Content:** what the performer workflow receives as its input, as a list of names and values (nested values as formatted JSON text). An email item shows its email view here. Everything is plain text.
- **Input metadata:** where the item came from and the reporting fields set when it was added.
- **Attempts:** one row per try with the run link, when it started, how long it took, its outcome (Successful, Business failure, System error or Cancelled) and the reason code.
- **Output:** the result and the reporting fields as plain text, with **Copy JSON**. A failed item shows its last error instead of a result.
- An email item whose content is missing keeps its email view on the page of the run that handled it.

## Export CSV

**Export CSV** on the item list downloads the items with the current **Status**, **Batch** and **Category** filters: reference, status, batch, source, the run that added it, times, attempts, wait and handling time, whether a person was needed, category, reason code and error message, then a column for each input field, output field and result member. The item content is never exported. A file holds at most 10,000 items: when there are more, the page says "Only the first 10,000 items were exported." A value that starts with =, +, - or @ is quoted so a spreadsheet does not treat it as a formula. Every export is recorded in the audit log.

## Re-queue

**Re-queue** is shown on **Failed** and **Abandoned** items if you hold the permission to manage queues.

1. Find the item. Filter by **Failed** or **Abandoned** to narrow the list.
2. Select **Re-queue** on its row.
3. The item moves back to **New**, its retry count is reset, and its last error is kept for reference.

An item in any other status cannot be re-queued, and the server refuses it.

## If you cannot see a button

New work queue, Add item, Re-queue and Export CSV are hidden or limited when your personas do not include the permission to manage queues. See [Getting started](/help/getting-started#personas-and-what-each-can-do).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

## Items that came from an email

When an item was created by an email inbox rule, the run that processes it can read that email's attachments. Each run (and each retry) is given that access for itself; a re-run of a finished run is not.
