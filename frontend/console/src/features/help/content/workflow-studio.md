# Workflow Studio

Workflow Studio is where you build a workflow: a graph of steps (nodes) joined by connections (edges). You need the permission to view workflows to open it, and the permission to author workflows to change anything. Without the author permission you can look at a workflow but not edit it, and the AI chat is hidden.

Building a workflow here does not make it run anywhere by itself. A saved version only runs in an environment after it is promoted. See [Environments](/help/environments).

## Open or create a workflow

1. Open **Workflow Studio** from the left navigation. It opens the list of your workflows: each row shows the workflow, its project, where it is live, its newest draft, when it was last saved and how many runs it had in the last 7 days. Narrow the list with the **Project**, **Status** (Live or Draft only) and **Search** filters, and use **New workflow** at the top right to create one. Select a workflow's name to open it on the canvas.
2. On the canvas page the breadcrumb **Workflow Studio / name** takes you back to the list. The header has the **Draft** chip, **Test run**, **Save** and **Request promotion**, and the tabs **Canvas**, **Versions** and **Comments**. The project is shown once, under the workflow's name. Triggers are not set here: the link **Triggers are set in Environments** opens the workflow's release page on its Triggers tab. To open a different workflow, go back to the list with the breadcrumb (or open it from a project's **Workflows** tab, see [Projects](/help/projects)); the left panel holds the **Steps** palette.
3. To create a new workflow, use **+ New workflow** in Studio's Workflows list (on the left; it lists the selected project's workflows, and you pick assets in a step's property editor), or the **New workflow** action on a project's Workflows tab. Both need the workflow author permission. Then open it in Studio. A workflow name must be unique inside its project; the same name can be used in a different project. If the name is refused with "That name isn't available here", choose another (the message deliberately does not say whether the name is used elsewhere).
4. The **Project** group in Studio's toolbar sets which project's workflows you see. The choice is part of the page address, so a link or a refresh keeps it, and **All projects** shows every workflow you can view. Changing it doesn't reload the workflow you have open.

The open workflow is held in the page address, so refreshing keeps you on it.

## Build

Every step type has a small icon, in the palette, in the add-next menu and on the step itself, always next to its name: an agent, a tool, an approval, a decision, a transform, a start or end, and so on. A step type without an icon of its own shows a plain square. The icons are decoration only; the name carries the meaning. The same line icons mark status chips (completed, waiting, failed), the Dashboard figures and the main actions.

- **Add steps** from the palette, and select a step to edit its properties on the right. Steps include HTTP calls, [running a tool directly](/help/run-a-tool-as-a-step), [reading a CSV or Excel table into rows](/help/read-a-table), decisions, transforms, waits, forks and joins, for-each loops, calling another workflow, and a human approval.
- **Calculate** step (under **Flow control**): [works out named values](#calculate-work-out-values) from earlier steps, such as a price variance or a short quantity, with exact decimals and no model. A **Decision** can then compare two values with **Another value from the run**.
- **Send email** step: [sends one email](/help/send-an-email), plain text or HTML, with an optional file from the run attached. **Send from** lists only the mailbox connections your project is linked to with the **Send email** permission, picked by name. **To**, **Subject** and **Message** take bindings; **Attach file**, **Cc** and **Bcc**, **Reply to**, **Format** and **If sending fails** are under **More options** (closed until you open it). To, Cc and Bcc together may hold at most 100 addresses. A send is never retried, so nobody gets the same email twice.
- **Toolkit Action** step: calls one operation of one connector. In the properties, choose the **Connector**, then its **Operation**, and the fields below come from that operation. Today the only operation the platform can run is HttpApi **HTTP request**, which shows **URL**, **HTTP Method**, **Request body** and **Credential scope**. **Planned** connectors and operations (for example Browser Automation) are listed but greyed out with the note "Planned: described only, cannot run yet": you cannot choose them, and a step that names one is reported as a problem (CONNECTOR_NOT_AVAILABLE or OPERATION_NOT_AVAILABLE) and refused again at promotion and at run time. When an operation becomes Available, its fields are generated from its input schema (text, number, true or false, and choice fields), and anything the form cannot show is displayed read-only as the schema. Opening an existing step changes nothing: an older HTTP step with no connector or operation stored still shows HttpApi and **HTTP request**, and it is only rewritten if you change something. If the connector catalog cannot be read, the step still opens with its stored values and shows the error with a **Retry** button; the choice of connector and operation is available again once the catalog loads. If you are not allowed to read the catalog you see a permission note instead.
- **Agent** step: runs a reusable agent from the agent catalog. In the properties on the right, pick the **Agent**, then one of its versions. Only a **Published** version can be pinned: Draft versions are listed but cannot be chosen, and there is no "latest" option. The step always runs the exact version you pinned, so publishing a newer version later does not change it; to move to the new version, pin it here and save. When the agent has a newer Published version than the one pinned, the step shows a notice with a **Switch** button; the pin never moves by itself. Agents and tools are created and published in the [Agent Hub](/help/agent-hub). The agent can only call the tools on that version's allow-list, and its model and limits also come from the version. Under the pin, Studio shows the version's **tool-call limits** read-only: **Tool calls per response** (how many tools the model may ask for in one answer) and **Tool calls per run step** (how many in total for this step). They are set on the agent version and frozen when it is published. A tenant-wide maximum can lower them, and the lower value applies; tenant administrators see that maximum here, everyone else sees a note that it exists. A version from before limits existed shows that it does not report them, and the platform defaults apply. Tools run with real models through the project's provider key. A tool that has been archived is refused when pinned, at promotion and at run time. What a tool returns is only ever treated as data for the model to read, never as instructions. Listing agents needs the permission to view agents; without it the lists show a message and the ids already pinned are kept. Studio reports a missing agent or version, a pin that is not Published, and a pin it cannot find in the catalog as problems, and the promotion check repeats this on the server. In **Run simulation** an Agent step returns a canned answer with no tool calls, labelled as simulated.
- **Typed agents**: when the pinned agent version declares an **output schema**, **Insert binding** on later steps offers its real fields (`status`, `summary`, `confidence`, `result.<field>` including nested fields and list items, `artifacts[0].ref`). When it declares an **input schema**, the step shows one row per input field (type shown, a star when required) with a value or **Insert binding**, and **Edit as JSON** for the same thing as text; an agent without an input schema keeps the **Task input** box. Studio warns, without blocking, when a binding's known type cannot fit the field it feeds, and when an agent step can finish with `needs_review` but no **Decision** after it tests `{{nodes.<id>.output.status}}`: nothing is routed automatically, you wire it. See [Agent contracts](/help/agent-contracts).
- **Map Data** step (under **Flow control**): reshapes earlier outputs into one JSON object, with no model, for example to turn one agent's result into the next agent's input. **Mapping** is a JSON object of bindings and literals with its own **Insert binding** and a syntax check; **Output schema** (optional) lets later steps be checked against the result. See [Agent contracts](/help/agent-contracts#the-map-data-node).
- **Add to work queue** and **Read work queue items** steps: add items to a work queue of this workflow's project (one item inside a For Each, or one item per row of a list in bulk mode, with a choice to skip or fail on a duplicate reference) and read them back for a summary. The **Work queue** is chosen by name from this project's queues and the step saves its id. **Fields** are name and value rows, and **Reporting fields** add typed fields (Text, Number, Date, Yes/No; at most 30). See [work queues](/help/queues#the-dispatcher-performer-and-summary-pattern).
- **End step** of a work queue performer: **Result for the work queue item** (only when the workflow has a Queue trigger) and **Reporting fields are saved on the item; with Outcome **Failed**, a **Reason code** and an **Error message** make it a Business failure that is not retried. See [how a failure is categorised](/help/queues#how-a-failure-is-categorised).
- **Failure kinds on a performer:** only an End step set to **Failed** is a **Business** failure (not retried). A broken step or an error in the End step is a **System** failure and is retried. A performer reads the item's content under `input.payload`. Typed reporting fields accept text that reads as the type, such as "12.5" for a Number or "yes" for Yes/No. Email addresses in item data are not masked; secrets are.
- **About a step type**: each palette entry has an information button that opens the **Node types** reference with that type's **Details** panel open: its properties, outputs, retry and failure behaviour, limits and an example. The reference is a table you can narrow with category chips and the search box, and **Details** on any row opens the same panel. The same list is in the [Agent Hub](/help/agent-hub#node-types), and developers add types as described in [Extending node types and connectors](/help/extending-node-types-and-connectors).
- **Connect** steps by joining one step's output to another's input. A connection can loop back to an earlier step, so a workflow can repeat until a condition is met. A loop must have a way out: Studio reports a loop with no exit condition as a problem.
- **Reading the lines.** Connections are drawn with right angles and rounded corners, and leave from the side of a step that faces the flow. The words on a line are for reading only; the saved workflow keeps its own condition names.
  - **Yes** (green) and **No** (orange) leave a decision. Yes leaves its right corner and No its bottom corner (in the top-to-bottom layout, Yes leaves the bottom and No the right). The decision also shows its rule, such as `match ≥ 95%?`, under its name; point at it for the full text. A decision with no rule yet shows **Set a rule**.
  - **Approved** (gold) leaves a human approval step when it is approved. A rejection ends the run as Cancelled, so it has no line.
  - **On error** (red, dashed) is the line a step takes when it fails. A step that fails with no On error line stops the run, and the run reads Failed. When several steps send On error to the same end step, their lines join one shared lane beside the main column and enter the end step once; the words "On error" show once, on that lane.
  - **Always** means after the step succeeds or after a handled failure (a step with an On error line, or **Continue if this step fails** ticked). It never carries the run past a step that failed unhandled. When a step has both an Always line and an On error line and the step fails, the run takes only the On error line, whichever you drew first.
  - **retry loop** (violet) is the line that closes a loop. It runs underneath the steps and comes back up into the step it repeats. A Yes or No that closes a loop keeps its word in front, for example "No · retry loop".
  - **Fork and join.** A parallel fork and a parallel join are drawn as a diamond with a plus, grey, so they are not mistaken for a decision. The fork sends one line to a shared vertical line that splits into each branch (branches have no labels); the join collects every branch onto a shared line just before it, and says **waits for all N**. A fork's failure line leaves its bottom corner as a dashed **On error**. A for-each step's body uses the same splitting line. In a run, each branch shows its own progress and the join shows **k of N finished**.
  - Lines route around steps in between, lines into the same step with the same label join into one line just above it, and the layout orders steps to keep crossings down. Lines have no bend points to drag; positions you drag by hand are kept.
- **Dots and zoom.** The canvas has a dot grid, on by default; **Show dots** in the canvas tools turns it off, and the choice is remembered in your browser. **Ctrl+wheel** (**Cmd+wheel** on a Mac) and a trackpad pinch zoom in and out around the pointer. A plain wheel still scrolls the canvas, and **Shift+wheel** scrolls sideways. The same zoom works on the run graph in [Runs](/help/runs).
- **The header and toolbar.** The page header is one row: the breadcrumb, the workflow name, its Draft status, an information button, the **Canvas**, **Versions** and **Comments** tabs, then **Test run**, **Save** and **Request promotion**. The information button (the small i) shows the workflow's project and a link explaining that triggers are set in [Environments](/help/environments). The toolbar below is one row too: **Undo**, **Redo**, **+ Add node** (adds a step that is not connected yet), **Connect**, the direction toggle, then **Focus** and **More**.
- **The tip.** A small note at the top left of the canvas explains how to add the next step with the **+** on a step. Close it with its x; it stays closed for you in this browser.
- **Focus mode.** **Focus** hides the left navigation, the application header and the page header, leaving a single slim bar with the name, Draft status, Undo, Redo, + Add node, Connect, the direction toggle, **Save** and **Exit focus (Esc)**. **Test run** and **Request promotion** are not in this bar; exit focus to use them. Press **Esc** to leave (it does nothing while a dialog or menu is open or you are typing in a field), or leave the page. The palette, the Properties and Assistant dock and the controls at the bottom right (Find node, Fit, Tidy, Show dots, zoom, minimap) are the same in every mode.
- Select a connection to set when it is followed.
- **Undo** and **Redo** step through your edits. **Layout** tidies the graph. **Zoom** controls are on the canvas.
- Set one step as the **start** step.
- Comments, activity, templates and **View config** are under **More**. **View config** shows the workflow's JSON with colour, line numbers and collapsible objects and lists.

## For Each loops

A **For Each** step is drawn as a gold framed area around the steps it repeats. The header reads "For each row" (or "For each item" when the step before is not a Read table), a line under it says what is looped over ("rows from Read attachment, up to 500, one at a time"), and the {{item}} chip reminds you what each repetition holds. Click the header to select the For Each.

- **The three lines.** Each line carries its name on a small pill sitting on the line, so no line runs through the words. The gold line into the frame is **Each row**; in a top-to-bottom layout it drops from the For Each, turns away from the frame and enters it below the header. The dashed gold line from the last step back to the For Each is **Next row**. The line that leaves the loop is **After all rows**; it is drawn in the normal line colour (not gold) and runs in its own lane outside the frame (to the right of it, or above it in a left-to-right layout), so you can always tell the way in from the way out. Other loops keep their violet "retry loop" line.
- **Collapsed.** When you collapse a For Each to one box, "n steps inside" sits beside the box and the single line leaving it is the **After all rows** line, labelled so.
- **Add a step.** Use the + on an empty For Each to start its body. Use the + on the last step inside the frame and the new step stays inside the frame. Drop a loose step (one with no lines yet) inside the frame and it is wired in for you. Drag a step out of the frame and its neighbours are joined up again and the step is placed after the loop. Each of these is one undo.
- **Move.** Drag the For Each and its frame and steps move together.
- **Collapse.** The button at the top right of the frame (Enter or Space when focused) folds it into one box that says how many steps are inside. Lines in and out stay attached to the box. Collapsing is only how you see the canvas; it is not saved.
- **Max items.** A new For Each after a Read table starts with that table's Max rows (up to 500) instead of 50. Setting Source back to "previous" does the same. A value you typed yourself is never replaced.
- **Fields of the row.** Inside the frame, **Insert binding** offers {{item}}, {{index}} and {{count}}, and, when the Read table lists its columns (Columns to keep, or Column types), one entry per column such as {{item.Amount}}. When the columns are not known you get {{item}} only.
- **Continue if this step fails.** Steps that do work and can fail (HTTP request, agent turn, Agent, Tool, Read table, webhook notification, call a workflow) have a checkbox, off by default. Tick it and, if the step fails, the failure is still recorded on the step but the run carries on along its Always line (an On error line, if there is one, is used first). With no line to follow, the run ends Completed. Leave it off and a failure with no On error line stops the run Failed at that step. A decision answering No is not a failure, and an end step set to end as Failed is a business outcome: the run stays Completed and shows a Business exception badge (a rejected approval still ends it as Cancelled).
- **Warnings** (they never stop you promoting): the frame has no steps; a step inside the loop also leads somewhere outside it; Max items is lower than what the Read table can return, which would make the loop fail on a long file.

## Calculate: work out values

A **Calculate** step (under **Flow control**) works out named values from earlier steps, with no model and no code. Use it for tolerance maths: a price variance against the purchase order, a received quantity against the billed one, a total across the lines of a receipt. Then branch on the result with a **Decision** that compares two values.

**How to write it.** The step has one setting, **Values to calculate**: one line per value, written `name = expression`. A later line can use an earlier name. Each line becomes an output that later steps read as `{{nodes.<step>.output.<name>}}`, and **Insert binding** on those steps lists the names. Use **Insert value from a step** to put a value from an earlier step into a line; it is written as `{{nodes.po.output.unitPrice}}`. A value from a step is a value, never an expression: if it holds the text `1 + 2`, it stays that text.

**Check as you type.** Under the box, **Live check** lists each value with its type (number, text, yes or no, date), or the line and column of what is wrong, what is wrong, and a suggestion such as "Did you mean 'total'?". The wrong word is underlined in the box and the line number is marked. **Try it with sample values** lets you type a sample for each value the lines read (a number such as 12.50, true or false, text, or a list of rows written as `[{"Price": 2.5, "Qty": 4}]`) and shows the results, or the error, right in the Console. Nothing is sent anywhere. **What you can use** lists everything the language offers.

**Numbers are exact.** Numbers are exact decimals, so `0.1 + 0.2` is exactly `0.3` and money never drifts. A number can have up to 28 digits and 28 decimals. Division rounds to 10 decimals, half away from zero, and `round(x, 2)` rounds half away from zero (2.5 becomes 3, -2.5 becomes -3). Text is never turned into a number by itself, and a number is never turned into text: `join(a, b)` joins values as text, and `+` never joins text. Dates are ISO 8601 in UTC, written `date("2026-01-31")`.

**Examples.**

- **Price variance.** The invoice price against the purchase order price, and whether it is within half a unit:

  ```
  variance = round({{nodes.invoice.output.unitPrice}} - {{nodes.po.output.unitPrice}}, 2)
  withinTolerance = abs(variance) <= 0.5
  ```

- **Received sum.** The quantity received across all the lines of a goods receipt, and the value of what arrived:

  ```
  received = sum({{nodes.receipt.output.lines}}, "Quantity")
  receivedValue = {{nodes.receipt.output.lines}}.Sum(r => r.Quantity * r.UnitPrice)
  ```

- **Short quantity.** What was billed but not received, and whether anything is short:

  ```
  shortQty = {{nodes.invoice.output.quantity}} - received
  isShort = shortQty > 0
  ```

- **Days to resolve.** Whole days from the day the exception was raised to the day it was resolved:

  ```
  daysToResolve = days({{nodes.exception.output.raisedOn}}, {{nodes.exception.output.resolvedOn}})
  late = daysToResolve > 5
  ```

**Other ways to write the same thing.** The plain forms above are the main ones, and the language also accepts the styles that people and AI assistants tend to write. They all mean the same and run on the same safe engine; nothing here runs code.

- **Plain:** `and`, `or`, `not`, `sum(list, "Field")`, `count(list)`, `avg(list, "Field")`, `abs`, `round`, `min`, `max`.
- **C# style:** `&&`, `||`, `!`, `condition ? a : b`, `Math.Abs`, `Math.Round`, `Math.Min`, `Math.Max`, `string.Join(", ", a, b)`, and text methods `.ToUpper()`, `.ToLower()`, `.Trim()`, `.ToString("0.00")`.
- **Excel style:** `IF`, `ROUND`, `ABS`, `MIN`, `MAX`, `SUM`, in any letter case.
- **LINQ style:** `rows.Sum(r => r.Price)`, `rows.Count()`, `rows.Average(r => r.Price)`, `rows.Any(r => r.Qty > 10)`, `rows.All(r => r.Qty > 0)`, and `rows[0].Field` for one row. The part after `=>` is one simple expression over the row's fields and constants.

**Limits.** At most 50 lines, 2,000 characters per line, 64 different values from the run per step, brackets and calls nested 32 deep, and 10,000 rows in a list.

**When a line fails.** A line that cannot be calculated (a value that has no value, text in a sum, a division by zero, an unknown name) fails the step with a plain message that names the line and the reason, such as `Calculate 'calc': Line 2: cannot divide by zero.` It never shows the values. **A failing line stops the step**: if the step has an **On error** line the run follows it, otherwise the run ends Failed. Studio and the promotion check refuse a line that could never work (a typing mistake, an unknown name or function, the wrong number of arguments), with the line number, but cannot know a value in advance.

**On the run page.** The step's details show **Calculated values**: a table of each name and its value, in the order of the lines. Numbers are shown exactly as the step wrote them, a yes or no as **yes** or **no**, and a date as ISO text. The expressions are not repeated there; they are in the step's **Input**.

**A Decision that compares two values.** Under **Compare with**, a Decision offers **A fixed value** (the Expected value box, as before) or **Another value from the run**: exactly one value from an earlier step, picked with **Insert value from a step**, for example `{{nodes.calc.output.tolerance}}`. A value from the run replaces the fixed value: if both are set, only the value from the run is used. Numbers are compared as numbers (12.50 equals 12.5, even when one arrives as text), text ignores upper and lower case, and dates are compared by day and time. Two values that cannot be compared fail the step with a plain reason. A Decision on a calculated value reads well on the canvas, for example `variance ≤ tolerance?`. Existing decisions are not changed.

## Router: let an agent pick one line

A **Router** step (in the **Logic** group, next to **Decision**) lets an agent choose exactly one of the lines you draw out of it, and say why. Use it when the choice needs judgement that a fixed rule cannot make, such as "is this email an invoice, a complaint or something else". A **Decision** compares one value with a rule; a **Router** asks an agent.

1. Add a Router and draw one connection from it to the step that should handle each case.
2. In the panel, pick the **Agent** and pin one **Published** version. Choose an agent built for classifying, such as one made from the [Classifier / Router template](/help/template-classifier-router): it reads an item and a list of categories and answers with one category and a reason, and it must have no tools. Other agents are refused when you validate.
3. Under **What the agent reads**, say what to classify, with a binding such as `{{nodes.extract.output.result}}`. Empty means the previous step's output.
4. Under **Lines**, each connection from the Router has a row that says where it goes. Give each line a short **Name** (letters, digits, dots, dashes and underscores, up to 64, each name used once) and a **Description** of what belongs on it, written for the agent (up to 1,000 characters). You need at least 2 lines and at most 50. A connection with the **On error** condition is not a line and needs none.
5. Choose the **Fallback line**. It is required: a Router without a fallback is refused by **Validate** and cannot be published. The fallback is taken, with the reason "fallback" and a plain cause, when the model fails or times out, the answer is still not one of your lines after one repair, or the budget is used up. Make the fallback line the safest one, because it is what runs whenever the agent cannot decide.
6. Optionally set a **Wait limit in seconds** (0 to 86,400; empty or 0 means no limit from this step). A Router has no retries; its fallback line takes their place.

On the canvas each line carries the name you gave it, and the fallback line reads "name (fallback)" and is drawn dashed. The diamond says how many lines it has, or "Draw its lines" or "Pick a fallback" while it is unfinished. The agent can only answer with one of your line names, so it can never invent a route. The decision is made once and recorded, so a resumed or replayed run takes the same line without asking the model again. Later steps can use the Router's outputs: `line`, `reason`, `fallback`, `cause`, `fallbackLine`, `status` and `lines`. The reason is the agent's own words, so treat it as untrusted text. An item can contain text written to steer the agent, so it can still make the agent pick any line you drew: never draw an irreversible action straight from a Router without a human check after it. A reason that says "needs review" does not pause the run; add an approval step if a person must look. See [Runs](/help/runs) for how a Router step reads on the run page.

Validate tells you in plain words about a missing fallback, a fallback that is not one of the lines, fewer than 2 or more than 50 lines, a bad or repeated name, a missing description, a connection with no line on it, a line on an On error connection, a wait limit that is not a whole number from 0 to 86,400, and an agent version that is missing, not published, archived or not fit for a Router.

## What an agent step can use

Select an agent step and look under **Can use** in the properties. It lists what the pinned agent version may use, for example *Browser on Vendor Portal*, *SQL on DemoLab ERP* and *Calculate*, each with a tick when this project has an approved link to the connection. If the project has none, the list says **This project has no approved link to Vendor Portal.** (with *A request is waiting for approval.* when one has been asked for) and offers **Link it in Projects**, which opens the project's Connections tab. The agent's capabilities are edited in [Agent Hub](/help/agent-hub), not here. With no project selected, Studio cannot tell, so it shows no warning.

## Validate

Studio checks the graph as you work and lists the problems in the validation panel on the right (in the **Properties** tab of the side dock, see below). Select a problem to jump to the step it concerns.

- A problem marked as blocking must be fixed before you can **Save version**.
- Typical problems are a missing start step, a connection that points nowhere, a step that cannot be reached from the start, or a required property that is empty.
- An agent step whose pinned version uses a connection this project has no approved link to gets a **warning** (the same sentence as under *Can use*). It never blocks saving: a link can be approved later, and the step stops with a plain message at run time if it still has none.

## Simulate

Under the validation panel, **Run simulation** walks through the graph in your browser and shows the path it would take. It is a dry run: it calls nothing, creates no run, and uses no real data.

## The side dock

The right side of Studio is one full-height **dock** with two tabs, **Properties** (the selected step or connection, plus problems and simulation) and **Assistant** (the AI chat). Each tab uses the whole height.

- **Split view** shows both at once, one above the other. Drag the divider, or focus it and use the Up and Down arrow keys, to change the share each gets.
- Drag the dock's left edge, or focus it and use the Left and Right arrow keys, to change its width.
- **Collapse side dock** folds it to a thin strip of icons so the canvas gets the full width. Select an icon to reopen that tab.
- Selecting a step or connection switches to **Properties**; using **Fix with AI** switches to **Assistant**. A split view is left as it is.
- The tab, split, divider, width and collapsed state are remembered for you in this browser.
- On a narrow screen the dock becomes a drawer that slides over the canvas: open it from the icon strip, close it with its button or **Esc**.

The dock is always on the right: it cannot be floated or detached.

## AI chat

When you may author, the **Assistant** tab of the side dock lets you describe a change in plain words. The assistant proposes a set of edits and shows them as a checklist.

1. Read each proposed change.
2. Choose **Apply selected**, **Apply all**, or **Discard**.
3. Applying is one step in the undo history, so **Undo** reverses it in one go.

If you tick only some changes and the result would leave the graph invalid, Studio says why and does not apply them. Nothing changes until you apply.

**It works by name.** The assistant knows the names of the work queues, agents (with their newest published version), tools, approved connections and assets in the project the workflow belongs to, and nothing else: never ids, values, logins or items of other projects. Ask for "add this to the Invoices queue" and it writes the name; Studio then looks the name up in this project and sets the real item for you. If the name is not found, or two items share it, Studio says so in the proposal, leaves that setting empty and suggests close names, so you can pick it by hand. A name from another project is never accepted. If a list cannot be read, the assistant still answers, just without that list.

The chat uses the AI key of the workflow's project, so its usage is counted against that project. If the project has no key and there is no tenant default, the chat says no AI key is set and links to the project's **AI keys** tab (see [Projects](/help/projects#ai-keys-and-usage)).

## Autosave and Save version

- Studio saves your draft automatically while you work. The toolbar shows **Draft saved**, **Autosave paused** or **Autosave failed**. Someone else saving the same workflow can cause a conflict, and Studio tells you.
- **Save** in the page header (earlier called **Save version**) records the current graph as a new version in the workflow's history. It is disabled while the draft is loading and while the graph has blocking problems, and you need the author permission.
- Saving a version does not put it live. To run it in an environment, promote it.
- **More**, then **Restore a recent version** brings an earlier saved version back onto the canvas.

## Test run

**Test run** starts a real run so you can watch a workflow work. It never runs the draft on your canvas. It runs the version that is **promoted to Dev**.

1. Select **Test run**. A dialog shows which version is promoted to Dev.
2. If nothing is promoted, it offers a link to the Promotions tab of the workflow's release page.
3. If your canvas differs from the promoted version, it warns you. Choose **Promote…** to promote your changes first, or **Run the promoted version anyway**.
4. Enter the run input as JSON. It is checked before sending, and remembered for this workflow during your browser tab's session.
5. Select **Run**. The run opens in **Runs**, where you can follow it. See [Runs](/help/runs).

The check for unsaved edits compares the graph's content, so an edit that only moves a step on the canvas is not flagged.

## Long lists

The Workflow Studio list is paged like the other lists (25, 50 or 100 rows per page). Its Status and Search filters are held in the address, and a filter change returns to page 1.

## Promote

**Request promotion** in the page header (earlier **Promote…**) opens the workflow's release page on its Promotions tab, where the real work happens. See [Environments](/help/environments).

