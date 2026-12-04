# Runs

A **run** is one execution of one version of a workflow. Execution > Runs lists them and shows what each one did. You need the permission to view runs to see the run list.

The page has two tabs, **Runs** and **Work queues**. The tab is held in the page address (`?tab=queues`), and the project choice carries across both tabs. The **Work queues** tab is the [work queues](/help/queues) page, which any signed-in user can open; without the permission to view runs you see only that tab.

## The run list

Each row shows the workflow name and version, the project, how it was triggered, the status, when it started and how long it took. Technical IDs appear in a lighter style underneath.

- **Filter** by status, workflow, project (including an explicit **All projects**) and a from and to date. The filters are applied by the server and are held in the page address, so you can share the link.
- **Started by** shows who or what began each run: a person, a work queue, an email, a schedule or a webhook. Filter it with **Started by** (Anyone, People, Queue, Email, Schedule, Webhook); the choice is held in the page address too.
- Use **Clear filters** to start again.
- Select **Load more** to see older runs.
- Select a row to open the run.

A run opens as a page of its own. The breadcrumb **Runs** link returns to the list you came from. The header shows the workflow name, a status chip, when it started, how long it took, the project and trigger, and the **Step details**, **Cancel run** and **Run again** buttons where they apply. A **Details** card on the right holds the run ID, workflow version, project, trigger and times. The graph and timeline are below the header.

Under that line a run shows **Started by**, and, for runs the Runner recorded, the machine and Runner it **Ran on** and the account it ran **as**. If a run waited for an approval or a timer and then continued on a different Runner, a line says **Resumed on** that machine.

The meaning of each status is in the [glossary](/help/glossary#run-statuses).

## Start a run

If you hold the permission to start runs, **Start run** is shown.

1. Select **Start run** and choose a workflow.
2. Enter the run input as JSON. It is checked before anything is sent.
3. Select **Start run** in the dialog. The run starts on the version promoted to Dev, never on a draft. A workflow with nothing promoted cannot be started.

## The run detail page

Select a run to see:

- The status, workflow, version, project, trigger, start and end times, and how long it took (or how long it has been running).
- **Input** and **Output**, the data the run started with and produced. Sensitive values, such as anything named like a password, secret, token or key, are shown as `[REDACTED]`. Long payloads are shortened. The output can also show `[secret withheld]` where a secret asset's value would have appeared. If the output could not be masked safely, it is not shown at all and the page says **Run output withheld: it could not be shown safely.** The same applies to the input, which then reads **Run input withheld: it could not be shown safely.** Both are shown as formatted, coloured JSON with line numbers, collapsible objects and lists, **Wrap** and **Copy**. Only spacing is added; if the text is not valid JSON, a note says so and it is shown exactly as received.
- The **workflow graph** and a timeline of the **node steps** the run went through, each with its own status, the failure reason where one was recorded, and any waits.
- **Run again of**, a link to the earlier run when this run was started with Run again.
- A banner when the run is waiting. A paused run names the person or role it is waiting on, the step, and the deadline. See [Approvals](/help/approvals). A run waiting on a timer says when it resumes.

While a run is not finished the page refreshes itself. It stops refreshing once the run reaches a final status, and pauses while the browser tab is hidden. **Back** returns you to the list with your filters.

When a run has failed or was cancelled, a red message at the top gives the reason that was recorded, or says none was.

**A failed step stops the run.** When a step fails and nothing handles the failure, no later step runs and the run reads **Failed**, in the list, the Dashboard and the run page. Under the status, one line names the step it stopped at and the step's own reason, for example "Failed at Read table: ...". A step is handled when it has an **On error** line or its **Continue if this step fails** box is ticked; then the run follows that route instead of stopping. An **Always** line means "after success or after a handled failure": it never carries the run past a step that failed unhandled. A decision whose answer is No is not a failure: the run page, the timeline and the issue list show it as a completed step whose result reads "no", with no Failed mark and no issue, in new and older runs alike (a decision that really errors, for example a bad rule, still shows as failed). An end step set to end as Failed is a business outcome, not a failed run: the run stays **Completed**, the run page shows a **Business exception** badge with the end step's summary as the reason, and a queue item that started it fails as a business outcome; a rejected approval still ends the run as Cancelled. A run started before this behaviour began keeps the old behaviour until it finishes.

## The run on the workflow graph

The run detail page is split in two. On the left is the **workflow graph** of the exact version the run executed, drawn the way it looks in Workflow Studio, with its saved layout. It is read only: you cannot move, connect or delete anything. On the right are the run's details and its timeline. Drag the divider, or focus it and use the Left and Right arrow keys, to change the widths. **Collapse timeline** gives the graph the whole width, and on a narrow screen the two panes stack.

The graph is always the version the run used. If a newer version has been promoted since, the run still shows the old graph. Use the zoom buttons, **Fit**, the scroll bars or the small map to move around.

Each step is marked with a badge and a ring, and the legend below the graph explains them. No state depends on colour alone: each has its own icon and its own ring pattern.

| State | Marked with |
| --- | --- |
| Done | solid ring, tick |
| Running | solid ring, play arrow, pulsing |
| Waiting for approval | long dashes, person, pulsing, with the words "Waiting for approval" |
| Waiting (timer or event) | short dashes, clock |
| Retrying | dash and dot ring, circular arrow |
| Failed | thick ring, cross |
| Cancelled | dotted ring, stop square |
| Not reached | faded, dashed ring, dash |

Connections the run actually travelled are drawn thick and blue, and the ones it did not use are thin and dashed. A loop that ran again shows its loop-back connection as taken. The graph updates with the timeline and stops updating when the run ends.

**For Each loops.** A loop is drawn as its gold frame. The header shows how far it has got, for example "Row 6, 5 done, 0 failed", with a thin progress bar. The total ("Row 6 of 8") appears once the loop is over, because the run record does not say how long the list was while it is still going. Each step inside shows a small "5 of 8 done" (or "5 done") note. The frame can be collapsed to one box. Select a step inside the loop and the step drawer shows that step's input and output; the timeline lists every visit of the step, one per row, and choosing a visit there shows that row.

**Selecting a step.** Select a step on the graph and its entry in the timeline is highlighted and scrolled into view. Select an entry in the timeline and the step is highlighted on the graph. The selection is held in the page address (`?step=`), so a link opens the run with that step selected.

If you do not have the permission to view workflows, the graph pane says so and the timeline still works.

## Step details

**Step details** (or selecting a step on the graph) opens a panel over the graph. Use **Previous** and **Next**, or the Left and Right arrow keys, to move through the steps in the order they ran. **Esc** or the close button closes it. It shows what the platform recorded for the step:

- Its status, when it started and finished, and how long it took. If a loop ran the step more than once, the visit number.
- The result summary the step gave, and the error category and message if it failed.
- For an approval step: who it is assigned to, the deadline, and, once decided, the decision, who decided and their comment. The input to an approval is what the step before it produced.
- The run's input on its first step, and its output on its final step.
- **Input** and **Output** of the step itself, the data this one step received and produced. They are read when you open the step, and refreshed every few seconds only while the step is still running or waiting. They are formatted like the run's own input and output. Sensitive values are shown as `[REDACTED]`. A value longer than 8,000 characters is cut: the panel says it is **shortened** and shows the start as plain text, not formatted JSON. If the platform could not redact a value safely it says **Withheld for safety** instead of showing it, and a step with no input or output says **None**.
- **Attempts**, one entry per try with its outcome, times and any error, for example "Attempt 2 of 3". Where the maximum number of tries was not recorded it says just "Attempt 2".
- **Model, tokens and cost**, the language model calls the step made: the model and provider, prompt and completion tokens, and cost in US dollars, with totals. If a step made many calls only the first are listed (it says "showing first 10 of 25") and the totals cover all of them. **No LLM calls** means the step made none. **Not recorded for this run** means the run is from before usage was tied to steps, so nothing can be said either way.
- **Calculate steps.** The step's details show **Calculated values**: a table of each name and its value in the order of the lines, numbers exactly as the step wrote them, yes or no for a true or false value and ISO text for a date. The expressions are not repeated there; they are in the step's **Input**. A line that fails shows its line number and plain reason under the step's attempts. See [Calculate](/help/workflow-studio#calculate-work-out-values).
- **Send email steps.** The **Email** section shows the email as it was sent, with a **Sent** badge: **From**, **To** (and **Cc**, **Bcc**, **Reply to** when used), **Subject**, **Attached** (name and size, or None), the message as text, **Sent at**, **Message id** and **Login used** (the login's name, never a password). An HTML message is shown as source text, never as a live page. If the email was not sent, a **Not sent** badge shows the plain reason. See [Send an email from a workflow](/help/send-an-email).
- **Agent steps.** A step that runs an agent (the Agent node) shows, in its **Output**, the agent's answer, how many model calls it used, and one entry for every tool call the model asked for: the tool's name, the arguments it sent, the result, and an outcome of **succeeded**, **failed** or **refused**. A **refused** call is one the agent was not allowed to make: the tool was not in the agent's pinned tool set, or the arguments did not match the tool's input schema. Nothing was sent anywhere for a refused call; the model was told it was refused and carried on. Tool arguments and results are shortened and redacted like any other value, and the recorded call never shows a credential, a session, or the full address that was called. An agent step that stops at its iteration limit or its context limit fails with a message that names the limit.
- For a workflow call, the workflow it called. It runs inside this run and has no run of its own.

Values from secret Text assets are never shown: an input property bound to one reads `[secret withheld]` and is marked **Secret withheld**, and the value is hidden wherever else it appears. In any web address, the part after the `?` is removed and replaced with `?[query removed]`, because it can carry keys or signatures. The scheme, host and path are kept.

Values are redacted and shortened exactly as elsewhere in Runs, and there is no way to show the raw value. The panel does not show service log lines. Where the platform records nothing, it says so in words rather than leaving a blank. If the step details cannot be loaded, the panel says why: you may lack the permission to view runs, the step may not exist, or the read failed, in which case **Try again** reads it again. The rest of the panel still shows.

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

## Add to work queue steps

When a step added items to a work queue, its output shows the item id and reference, or for a bulk add how many rows were **added** and **skipped**. A retry or replay of the step adds nothing more, and the step shows an **Already added** badge. See [work queues](/help/queues#the-dispatcher-performer-and-summary-pattern).

## Known limits

- Runs started on an older build of the platform (from before cancellation reached sub-workflows) may be unable to cancel their sub-workflows.
- When a run has several approvals open at once, it can show **Running** after the first is decided, even though others are still waiting.

## Steps, issues and formatted JSON

Above the graph, every run shows **totals**: steps, agent steps, model calls, cost and duration. A run with no agents shows 0 model calls and $0.00.

If something went wrong, an **Issues** list sits under the totals, one issue per row with a severity chip (**Error** red, **Warning** amber, **Note** grey), a plain message, a count when the same issue happened more than once, and an action on the right. **Go to step** opens the Steps tab on that row. **How to fix** shows the fix text right there. **Show full** opens the whole payload. The list is hidden when there are no issues.

The run page has two tabs, **Run** (the graph, details and timeline) and **Steps**. The **Steps** tab is a table of every step, newest first, with Time, Step, Kind, Outcome, Result, Model and Duration. The Step column shows the step's name with its id in brackets, and Kind shows the type, for example "Agent (agent.invoke)". A step with problems also shows a **Refused** (red) or **Not saved** (amber) chip, only on the step that produced the problem. The **Issues** card, the agent details and the tool call list each collapse with their chevron (the Issues card remembers its state), and an issue seen several times expands to show each place with its own **Go to step**. Filter by **Outcome** (All or Problems only), by **Kind**, or search by text. The list refreshes itself every few seconds while the run is going and stops when it ends; rows you opened stay open.

Select a row (or press Enter on its name) to expand it in place and select it again to close it. You see the start and end, duration, attempts, the error with a plain fix when one is known, and the input and output. Agent steps add the agent and its version, model calls, tokens, cost, iterations, and the tool calls it made, newest first (the first 5, then **Show all**). Each tool call opens to its arguments and result. Only what the platform recorded is shown. If a value was cut to keep the list light, **Show full** loads all of it. A value that could not be shown safely says it was withheld, and masked values (such as `[REDACTED_SECRET]`) are marked.

A **Router** step shows a **Took** box at the top of its details. It reads "Took: invoice" and then **Why:** with the agent's reason, written as plain text, then the **Other lines** with their descriptions. If the agent said a person should look at its answer, a **Needs review** chip says so. If the agent could not decide, the box reads "Took: other (fallback)", shows a **Fallback** chip and says why in a plain **Cause** (for example "the model timed out"); the word "fallback" is never shown as if it were the agent's reason. A Router is an agent step, so the agent block under the box shows its model calls, tokens and cost like any other agent step.

Wherever the Console shows JSON, text values that are themselves JSON are shown **decoded** as nested, formatted JSON, with a small "decoded" label. **Show as stored** switches back to the exact original text, and **Show decoded** returns. Arrays longer than 20 items show the first 20 and a clickable "N more" line. **Copy** copies the stored text, not the decorated view, and the search box highlights matches and counts them.

## Called agents in a step

When an agent in a step called other agents, the step's details show **Called agents** under its tool calls. Each line is one call: the agent's name, a small **agent** tag, a status and how long it took. A tick and **Done** mean it finished. A call that was not allowed or did not finish shows a short word instead, such as **Not allowed**, **Loop blocked**, **Too deep**, **Limit reached**, **Bad input**, **Timed out**, **Blocked** or **Failed**. A called agent that went wrong shows a word for what happened: **Sign-in** (it could not sign in to its data source), **Limit reached** (it used all its allowed model turns), **Bad answer** (its answer did not match its output contract), **Gave up** (it reported that it could not do the task), **Model error**, **Tool fault** or **No answer**. Hover over the word to read the plain explanation. A word the page does not know shows **Failed** or **Blocked**.

In the **Tool calls** list, a call to an agent or a capability shows its readable name (for example "Vendor checker") instead of the generated tool name. The generated name stays in the raw JSON view.

Only the step's own calls show at first. Press the arrow beside a line to see the agents it called. Press an agent's name for its details: **Tokens and cost**, and, for a call that was refused or failed, **Why** in one sentence. The platform does not keep the inputs, answers or prompts of called agents, so they are not shown. If the list is long, **More not shown.** tells you the end was cut.

## Long lists

The run list is paged like the other lists: choose 25, 50 or 100 rows per page and use the previous and next buttons. It does not know the total, so the bar says **more available** and has no last-page button. The page and filters are held in the address, and a filter change returns to page 1.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
