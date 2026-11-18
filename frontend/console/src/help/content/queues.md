# Queues

A **queue** holds work items: small pieces of work, such as one invoice or one customer record, waiting to be processed one by one. Execution > Runs has two tabs, **Runs** and **Queues**. The **Queues** tab lists the queues in your tenant and the items inside them. Any signed-in user can look at queues. (Queues used to have their own item in the left menu. An old `/queues` link still works: it opens the Queues tab with the same project choice.)

**Important:** today a queue stores items and shows their status, but nothing picks the items up and processes them yet. Items you add stay **New** until a worker that consumes queues is connected. Until then, treat Queues as a place to stage and track work.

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

Open a queue to see its items in a table: status, reference, priority, retries, created, started and ended times, and the last error.

- Use the **Status** filter to show only one status. **All** removes the filter.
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

Each item remembers how many times it has been retried and its last error. The retry history is only that count and the last error, not a full log.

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
