# Runs

A **run** is one execution of one version of a workflow. Execution > Runs lists them and shows what each one did. You need the permission to view runs to open this area.

## The run list

Each row shows the workflow name and version, the project, how it was triggered, the status, when it started and how long it took. Technical IDs appear in a lighter style underneath.

- **Filter** by status, workflow, project (including an explicit **All projects**) and a from and to date. The filters are applied by the server and are held in the page address, so you can share the link.
- Use **Clear filters** to start again.
- Select **Load more** to see older runs.
- Select a row to open the run.

The meaning of each status is in the [glossary](/help/glossary#run-statuses).

## Start a run

If you hold the permission to start runs, **Start run** is shown.

1. Select **Start run** and choose a workflow.
2. Enter the run input as JSON. It is checked before anything is sent.
3. Select **Start run** in the dialog. The run starts on the version promoted to Dev, never on a draft. A workflow with nothing promoted cannot be started.

## The run detail page

Select a run to see:

- The status, workflow, version, project, trigger, start and end times, and how long it took (or how long it has been running).
- **Input** and **Output**, the data the run started with and produced. Sensitive values, such as anything named like a password, secret, token or key, are shown as `[REDACTED]`. Long payloads are shortened. Both are shown as formatted, coloured JSON with line numbers, collapsible objects and lists, **Wrap** and **Copy**. Only spacing is added; if the text is not valid JSON, a note says so and it is shown exactly as received.
- A timeline of the **node steps** the run went through, each with its own status, the failure reason where one was recorded, and any waits.
- **Run again of**, a link to the earlier run when this run was started with Run again.
- A banner when the run is waiting. A paused run names the person or role it is waiting on, the step, and the deadline. See [Approvals](/help/approvals). A run waiting on a timer says when it resumes.

While a run is not finished the page refreshes itself. It stops refreshing once the run reaches a final status, and pauses while the browser tab is hidden. **Back** returns you to the list with your filters.

When a run has failed or was cancelled, a red message at the top gives the reason that was recorded, or says none was.

## Cancel

**Cancel run** is shown on runs that have not ended, if you hold the permission to cancel runs.

1. Select **Cancel run**.
2. Optionally give a reason, then confirm with **Cancel run**. Choose **Keep running** to back out.

Cancelling is polite, not instant. The step that is running finishes, cleanup runs, and then the run ends as **Cancelled**. Until then the run keeps its current status and shows **Cancellation requested** beside it. Cancellation reaches the run's sub-workflows and parallel branches too. It cannot be undone.

## Run again

**Run again** is shown only on runs that have ended, if you hold the permission to start runs.

1. Select **Run again**. The dialog explains what will happen.
2. Confirm. A **new** run starts with the same input as this one, using the version **currently promoted to Dev**. That may not be the version the original run used. The original run is not changed.

Run again is refused if the workflow has been deleted.

## Known limits

- Runs started on an older build of the platform (from before cancellation reached sub-workflows) may be unable to cancel their sub-workflows.
- When a run has several approvals open at once, it can show **Running** after the first is decided, even though others are still waiting.
