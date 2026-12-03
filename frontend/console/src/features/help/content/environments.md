# Environments

Release > Environments shows what is live. A workflow's saved versions only run once a version is **promoted** to an environment (such as Dev, Staging or Prod). You need the permission to view workflows to open this area. Promoting needs the promote permission, and managing triggers or restoring a version needs the author permission.

## The environments list

Each row is a workflow, with a column for each environment.

- A cell shows the live version, who promoted it and when. **Not live** means nothing is promoted there.
- **Newer draft** means a draft was saved after the live version. It is not live and nothing is waiting for approval. It is only a reminder that there is unreleased work.
- Use the **Project** filter to narrow the list. **All projects** shows every workflow in your tenant, with its project in the Project column because the same workflow name can exist in two projects. The filter is held in the page address.
- Select **Load more** to see further workflows.
- Select a workflow to open its release page.

## A workflow's release page

The release page has four tabs. The tab is held in the page address (`?tab=`), so you can link to it. The header shows the workflow's name, a chip for where it is live (or **Not live yet**), its project and latest version, and the links to its runs and to its draft in Workflow Studio. The tabs sit under the header, a **Details** card on the right lists the workflow ID and the version live in each environment, and the breadcrumb **Environments** link takes you back to the list.

### Live config

Shows, per environment, the graph and the JSON that is live. It is read-only.

- **Structure** shows each step as a card. A coloured badge names the step type (for example `toolkit.http` or `approval.human`), the start step is marked **Start** and an end step **End**. Settings are coloured by kind: names, text, numbers, true or false, and empty values. A web address is a link that opens in a new tab. Expressions such as `{{nodes.fetch.output.body}}`, code and JSON settings appear in a boxed, coloured viewer. Connections are listed as `from → to (condition)`.
- **JSON** shows the whole definition with colour and line numbers. Select the arrow beside a line to collapse an object or list, or use **Collapse all** and **Expand all**. **Wrap** wraps long lines and **Copy** copies the whole text. A very long definition shows its first lines with a **Show more** button.
- The viewer shows exactly what the server returned. Only spacing is added to make JSON readable, and sensitive values stay as `[REDACTED]`. Colours follow your light or dark theme.

### Versions

The history of saved versions, with who saved each one and when.

- **View** a version read-only.
- **Compare** two versions to see a structured difference.
- **Restore** copies an old version to a new draft version. The old version is never changed. Restoring needs the author permission and asks you to confirm.
- **Promote…** takes you to the Promotions tab with that version selected.

### Promotions

This is where you promote and roll back.

1. Choose the **Version to promote**.
2. Read the promotion check. It lists the credentials the version would be granted. If it lists problems under **This version can't be promoted yet**, fix them first and save a new version.
3. Choose **Promote vN to** the environment you want, then confirm.
4. The history underneath shows who promoted what, and when.

To undo a promotion, choose **Roll back** for that environment and select **Confirm rollback**. Rolling back changes what runs, so it asks for a second click.

#### Maker-checker

Some environments require a separate approver. The page tells you which ("Promoting to Staging or Prod must be approved by someone other than the version's author", for example). When you try to promote a version you saved yourself to one of those, the server refuses and the page shows its message beginning **Refused by maker-checker**. Ask another person who holds the promote permission to promote it. This follows the tenant's **Require a second person** setting (Personas > Approval rule): when an Admin turns it off, you can promote your own version.

Which environments need a separate approver is configuration on the server. By default Dev does not, and Staging and Prod do.

If you do not hold the promote permission, the buttons are hidden and the page tells you it is read-only.

### Triggers

Triggers start the workflow without anyone pressing a button. This is the only place triggers are set; Workflow Studio's canvas links here.

- **Schedule:** pick a preset or type a cron expression. A bad expression is rejected with a readable message. Schedules are checked about every 15 seconds.
- **Webhook:** creates a URL that starts the workflow when called. Its **secret is shown only once**, when you create it, so copy it then.
- **Queue:** processes the items of one queue of the workflow's project, one run per item. Pick the queue and set **Max concurrency** (default 1; the server refuses a number above your tenant's limit and says what the limit is). The row shows the queue name and concurrency, and you can change the concurrency. See [Process queue items with a workflow](/help/queues#process-queue-items-with-a-workflow).
- Each trigger can be enabled or disabled.
- **Delete** removes a trigger of any kind after you confirm. Runs it already started keep their history.

Each firing of a schedule or webhook runs the version promoted to Dev, with an empty input. A webhook's request body is not passed to the run. A Queue trigger runs the same promoted version once per item, with the item as the input.

## Running a workflow

A promotion does not start a run. Start one from [Runs](/help/runs), from a trigger, or with Test run in [Workflow Studio](/help/workflow-studio).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
