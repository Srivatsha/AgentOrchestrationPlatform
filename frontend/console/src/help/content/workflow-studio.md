# Workflow Studio

Workflow Studio is where you build a workflow: a graph of steps (nodes) joined by connections (edges). You need the permission to view workflows to open it, and the permission to author workflows to change anything. Without the author permission you can look at a workflow but not edit it, and the AI chat is hidden.

Building a workflow here does not make it run anywhere by itself. A saved version only runs in an environment after it is promoted. See [Environments](/help/environments).

## Open or create a workflow

1. Open **Workflow Studio** from the left navigation.
2. Pick a workflow from the list on the left, or open it from a project's **Workflows** tab (see [Projects](/help/projects)).
3. To create a new workflow, use **+ New workflow** on the Workflows tab of Studio's resources panel (on the left), or the **New workflow** action on a project's Workflows tab. Both need the workflow author permission. Then open it in Studio.

The open workflow is held in the page address, so refreshing keeps you on it.

## Build

- **Add steps** from the palette, and select a step to edit its properties on the right. Steps include HTTP calls, decisions, transforms, waits, forks and joins, for-each loops, calling another workflow, and a human approval.
- **Connect** steps by joining one step's output to another's input. A connection can loop back to an earlier step, so a workflow can repeat until a condition is met. A loop must have a way out: Studio reports a loop with no exit condition as a problem.
- Select a connection to set when it is followed.
- **Undo** and **Redo** step through your edits. **Layout** tidies the graph. **Zoom** controls are on the canvas.
- Set one step as the **start** step.
- Comments, activity, templates and **View config** are under **More**. **View config** shows the workflow's JSON with colour, line numbers and collapsible objects and lists.

## Validate

Studio checks the graph as you work and lists the problems in the validation panel on the right. Select a problem to jump to the step it concerns.

- A problem marked as blocking must be fixed before you can **Save version**.
- Typical problems are a missing start step, a connection that points nowhere, a step that cannot be reached from the start, or a required property that is empty.

## Simulate

Under the validation panel, **Run simulation** walks through the graph in your browser and shows the path it would take. It is a dry run: it calls nothing, creates no run, and uses no real data.

## AI chat

When you may author, the chat panel on the right lets you describe a change in plain words. The assistant proposes a set of edits and shows them as a checklist.

1. Read each proposed change.
2. Choose **Apply selected**, **Apply all**, or **Discard**.
3. Applying is one step in the undo history, so **Undo** reverses it in one go.

If you tick only some changes and the result would leave the graph invalid, Studio says why and does not apply them. Nothing changes until you apply.

## Autosave and Save version

- Studio saves your draft automatically while you work. The toolbar shows **Draft saved**, **Autosave paused** or **Autosave failed**. Someone else saving the same workflow can cause a conflict, and Studio tells you.
- **Save version** records the current graph as a new version in the workflow's history. It is disabled while the draft is loading and while the graph has blocking problems, and you need the author permission.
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

## Promote

**Promote…** opens the workflow's release page on its Promotions tab, where the real work happens. See [Environments](/help/environments).
