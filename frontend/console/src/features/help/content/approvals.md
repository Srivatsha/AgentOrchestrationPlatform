# Approvals

Some workflows pause at a step that needs a person to decide. That step creates an **approval task** and the run waits, in the **Paused** status, until someone approves or rejects it. Execution > Approvals is the inbox for those tasks. You need the permission to decide approvals to see it, and you only see tasks you are allowed to decide.

## The inbox

The inbox has three tabs, **Waiting for me**, **Team** and **Decided**. The tab is held in the page address (`?view=`).

### Team

The **Team** tab lists every pending task of every workflow in the projects you can reach, plus your own. You can open and decide only the tasks that are assigned to you; any other row is read-only and says **Assigned to someone else**.

### Waiting for me

Each row shows:

- the step that is waiting, and the workflow and version, with the workflow's project beside it (workflow names are only unique inside a project),
- a link to the run,
- who it is waiting on (the real person or role it is assigned to),
- the **SLA**: the deadline for a decision. A task past its deadline is marked **overdue** in red.

### Resolved

Closed tasks show the decision, who made it, their comment and when.

## Review and decide

1. In **Waiting for me**, open a task to review it.
2. Read the run input and the output of the step before the approval. The page shows them as the server returns them, with sensitive values hidden. If a long payload was shortened, a notice says so. They appear as formatted, coloured JSON that you can collapse and copy; only spacing is added, and text that is not valid JSON is shown exactly as received with a note.
3. Choose **Approve** or **Reject**.
4. A rejection needs a comment. Approving may have one.
5. Submit your decision. A message confirms **Decision recorded**, and the task leaves the Waiting for me tab.

### What approve and reject do

- **Approve:** the run continues past the approval step.
- **Reject:** the run ends as **Cancelled**. The dialog says so before you submit.

A decision cannot be undone.

## Project links tab

People who can approve connections (permission to publish connections) also see a **Project links** tab (`?view=links`). It lists requests that let a project use a connection, or change the login or data it uses, newest first, each with who asked and when. A request you made yourself says **Your request**.

Choose **Review** to open the request. It shows the **project**, the **connection**, where it **goes** (the approved destination), what the project **signs in with** and where that login comes from (**Project login of ...**, **Shared login** or **This connection's own login**), the lines **That login also reaches** (every other connection or project the same login already goes to), and **what runs may do** (everything the connection offers, or only the picked items). A change also shows what it replaces. Add an optional **Comment**, then **Approve**, or **Reject** (after a confirmation).

- **You cannot approve your own request.** Approve and Reject are off for the person who asked; someone else must decide.
- **The login must be read-only** (SQL Server connections). The panel shows **Login: read-only**, **can change data**, **could not be checked fully** or **not checked yet**, with a **Check this login** button. **Approve** is off until the login is read-only (see [Project connections](/help/project-connections#the-projects-login-must-be-read-only)).
- Approving lets runs in that project use the login at once. Rejecting a new link removes it so a new request can be made; rejecting a change leaves the current login and data in force.
- **Someone else already decided this request** means another approver was first. Refresh the tab.

See [Project connections](/help/project-connections).

## Messages you may see

- **This task was already resolved by someone else.** Another person decided it first. Your decision was not applied. Open the Decided tab to see what they decided.
- **You are not allowed to decide this approval. It is assigned to someone else.** The task is assigned to another person or role.
- **This approval no longer exists. Refresh the list.** The task was removed, for example because the run was cancelled. Refresh the inbox.
- **You do not have permission to view approvals.** Your personas do not include approvals. Ask an administrator.

If you double-click Submit, the second click is recognised as the same decision. If two people decide the same task at nearly the same moment, one of them gets the **already resolved** message.

## Waiting runs

The run page for a paused run shows a banner that names who it is waiting on, at which step, with the SLA deadline. If you can use approvals, the banner links to the inbox. See [Runs](/help/runs).

## Known limits

- Creating an approval task can take several seconds when no mail server is reachable.
- A task left pending on a run that was cancelled can still be decided, but nothing happens as a result.

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
