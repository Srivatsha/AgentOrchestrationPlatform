# Dashboard

The Dashboard is the first page after sign-in. It shows the key figures, two trend charts, then the runs, approvals and problems that need a look. You need the permission to view runs to see it.

## Period, project and Start run

- The header has a project picker, a period picker (**Today**, **Last 7 days** or **Last 30 days**; the default is 7 days), **Refresh**, and **Start run** when you have permission to start runs. Start run opens the same dialog as the Runs page and takes you to the new run.
- The project choice is held in the page address (`?projectId=`), so a link or reload keeps it. Choose **All projects** (the default) for the whole tenant.
- The period applies to the figures counted over a window (run outcomes, success rate, LLM cost) and to the Recent runs and failed-run lists. Approvals waiting and the queue backlog are current counts, so the period does not change them.
- The project applies to the run figures and the two run lists. Approvals, queue and cost figures cover all projects, and say so when a project is selected.

## Key figures

- **Runs:** runs queued, running, paused or finished in the period, with how many are running now.
- **Success rate:** completed runs divided by completed plus failed runs in the period. A dash means none finished.
- **Waiting for you:** approvals waiting for a decision right now, and how many are past their deadline (SLA). It has an accent bar when any are waiting.
- **Failed runs (24 h):** runs that failed in the last 24 hours (it does not follow the period). The number opens Runs filtered to Failed runs since yesterday's date; the Runs date filter works in whole days, so the list can include a few runs just over 24 hours old.
- **Queue backlog:** queue items waiting to be processed, with how many are in progress. It shows only while some items are waiting.
- **LLM cost:** model usage cost recorded in the period, in US dollars, with the number of calls.

## Trend charts

**Runs per day by outcome** stacks completed, failed and cancelled runs for each day, and **LLM cost per day** draws the daily cost as a line with the period total. They follow the project and the period (7 or 30 days); for **Today** they show the last 7 days and say so. Hover a day, or tab to it, to read its figures. A chart that cannot load says so and leaves the rest of the page working.

## Cards

- **Recent runs:** the latest runs in the period, with status, start time and duration. **View all** opens the Runs page.
- **Waiting for you:** the first pending approvals, with their deadline. **Approvals** opens the inbox. It covers all projects.
- **Needs attention:** approvals past their SLA, failed or abandoned queue items, and the latest failed runs, each with a link.

A card that cannot load says so on its own and leaves the others working.

## When something looks wrong

- A red error line at the top means the key figures could not be loaded. Select **Refresh**, and if it persists ask an administrator.
- Queue items count only once a worker takes them. See [Queues](/help/queues).

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
