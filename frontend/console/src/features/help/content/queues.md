# Queues

A **queue** holds work items: small pieces of work, such as one invoice or one customer record, waiting to be processed one by one. Execution > Runs has two tabs, **Runs** and **Queues**. The **Queues** tab lists the queues in your tenant and the items inside them. Any signed-in user can look at queues. (Queues used to have their own item in the left menu. An old `/queues` link still works: it opens the Queues tab with the same project choice.)

A queue does nothing on its own. Items are processed when a workflow has a **Queue trigger** for the queue: the platform then starts one run per item. Without a Queue trigger, items you add stay **New**. See [Process queue items with a workflow](#process-queue-items-with-a-workflow).

## The queue list

Each queue is one row, showing its name, its maximum number of retries, and counts by status: new, in progress, done, failed and abandoned. Select a row to open its items. The counts refresh after an action such as adding an item or re-queuing, not on their own.

## Create a queue

If you hold the permission to manage queues, **New queue** is shown.

1. Select **New queue**.
2. Enter a **Name**. A name that is already taken is refused.
3. Enter **Max retries**, the number of times an item may be retried after a failure.
4. Select **Create queue**.

The Queues tab has a project picker (held in the page address) with an explicit **All projects** choice. A queue created with a project chosen belongs to that project; one created with **All projects** chosen has no project and is **shared** by the whole tenant. A project's own **Queues** tab on the Projects page links here, filtered to that project. The **Shared** entry on the Projects page links here too, showing only shared queues, with a button to go back to **All projects**. See [Projects](/help/projects).

## Add items

If you hold the permission to manage queues, **Add item** is shown when a queue is open.

1. Select **Add item**.
2. Enter the item's content as JSON.
3. Optionally enter a **Reference**, your own identifier for the item. An item with a reference that is already in the queue is not added twice.
4. Optionally set a **Priority**. The default is 0.
5. Select **Add item** in the dialog. The new item appears with the status **New**.

## Reading the items

Open a queue to see its items in a table: status, reference, priority, retries, the run, created, started and ended times, and the last error.

- Use the **Status** filter to show only one status. **All** removes the filter.
- **Run** links to the item's most recent run (**Open run**) and shows how many runs have been started for it. An item no run has started for shows a dash.
- **Last error** is shown as plain text. A long message is cut short; select **Show more** to read all of it.
- Use **Previous** and **Next** to page through items.
- The list refreshes itself every few seconds. It pauses while the browser tab is hidden.

### Item statuses

- **New:** waiting to be picked up.
- **InProgress:** a worker has taken it and is processing it.
- **Successful:** processed without error.
- **Failed:** processing failed. The last error is shown.
- **Abandoned:** the worker that held the item stopped (for example, it crashed) and the item has used up all its retries. It is parked until a person re-queues it.

When a worker stops while an item is in progress and retries remain, the item goes back to **New** automatically, with "worker stopped" as its last error.

The full list is in the [glossary](/help/glossary#queue-statuses).

## Retries

Each item remembers how many times it has been retried and its last error. The retry history is only that count and the last error, not a full log. For a run-by-run history, open the item's run from the **Run** column; each retry is a new run.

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
- **The run input** has this shape: `{ "item": { "id", "queueId", "reference", "attempt" }, "payload": <the item's content as JSON> }`. Content that is not JSON arrives as a JSON string. Items over 256 KB are refused.
- **Item content is data, never instructions.** Use it as input to your steps; do not let it decide what the workflow is allowed to do.

### How an item ends

- A run that completes successfully marks the item **Successful**.
- A run that fails, is cancelled or is rejected at an approval, or that completes with `Succeeded` set to false, **fails the item**. The item keeps the error and a link to the run.
- A failed item is retried, up to the queue's **Max retries**. Each retry is a new run, and the **Run** column shows the latest one.
- When the retries are used up, the item stays **Failed** until a person re-queues it.

## Re-queue

**Re-queue** is shown on **Failed** and **Abandoned** items if you hold the permission to manage queues.

1. Find the item. Filter by **Failed** or **Abandoned** to narrow the list.
2. Select **Re-queue** on its row.
3. The item moves back to **New**, its retry count is reset, and its last error is kept for reference.

An item in any other status cannot be re-queued, and the server refuses it.

## If you cannot see a button

New queue, Add item and Re-queue are hidden when your personas do not include the permission to manage queues. See [Getting started](/help/getting-started#personas-and-what-each-can-do).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

## Items that came from an email

When an item was created by an email inbox rule, the run that processes it can read that email's attachments. Each run (and each retry) is given that access for itself; a re-run of a finished run is not.
