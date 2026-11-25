# Dashboard

The Dashboard is the first page after sign-in. It shows live totals for runs, approvals, queues, cost and recorded sessions. You need the permission to view runs to see it.

## Time window and project

- Choose **24 hours**, **7 days**, **30 days** or **90 days** to set the window. The default is 7 days.
- Select **Refresh** to reload the numbers.
- The project picker sits in the page header and its choice is held in the page address (`?projectId=`), so a link or reload keeps it. Choose **All projects** (the default) for the whole tenant. When a project is selected, only the run cards follow it. Every other card covers all projects and is labelled **All projects**. The run cards are labelled **Selected project**.

## What each card counts

Some numbers are current counts, and some are counted over the time window. The window only applies where it says so below.

### Run cards

- **Running:** runs that are queued or running right now (running includes dispatched and retrying runs). The line underneath shows how many runs are paused on an approval. This is a current count, not windowed.
- **Success rate:** completed runs divided by completed plus failed runs, counted over the window. It shows a dash when no run finished in the window. Cancelled runs are not part of it. The line underneath shows the completed and failed counts. The card is highlighted as a warning when the rate is under 90%.

### Approval cards

- **Approvals pending:** approvals waiting for a decision right now, with how many have passed their deadline (SLA). This is a current count. The card turns red when any are overdue.
- **Median approval time:** the middle time to a decision, for approvals a person decided within the window. A dash means none were decided.

### Queue cards

- **Queue items (new):** items waiting to be processed. The line underneath shows items in progress and abandoned. These are current counts.
- **Queue throughput:** items that finished successfully within the window. The line underneath shows items that failed in the window and the average processing time.

### Other cards

- **LLM spend:** the model usage cost recorded in the window, in US dollars, with the number of calls.
- **Recorded sessions:** agent sessions the platform has recorded. The number shown is the active sessions, with how many started in the window. It counts recorded sessions, not live agent activity.

## When something looks wrong

- A red error line at the top means the numbers could not be loaded. Select **Refresh**, and if it persists ask an administrator.
- Queue items count only once a worker takes them. Nothing processes queue items automatically yet, so new items stay in the new count until a worker is connected. See [Queues](/help/queues).

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
