# Projects

A **project** groups related workflows, assets, queues and runs, so a team can see its own work without the rest of the tenant's. You see only the projects you are a **member** of. Admins see every project. Creating, editing, archiving and managing members need the permission to manage projects, and for an existing project you must also be an Admin or an owner of it.

## The Projects page

With no project chosen the page is **All projects**: it lists your projects, starting with a **Shared** entry (see below), and you open one by selecting its name or by using the project picker at the top right of the page. The picker's address is `/projects/` followed by the project, so a link opens that project. The page then shows the selected project as a page of its own: a breadcrumb back to **Projects**, its name with an **Active** chip and its description, the project picker and the New project, Edit and Archive project buttons at the top right (each only if you may use it), a row of totals, up to seven tabs attached to the header, and a **Details** card with the project ID and when it was created. The tab is held in the page address (`?tab=`).

On **All projects** the table shows each project's **Workflows**, **Members**, **Runs (7 days)** and a **Status** chip. People who may restore projects also get a **Status** filter, **Active** or **Archived**.

### Totals

- **Workflows:** how many workflows the project has.
- **Run success rate:** completed runs out of completed plus failed, with both counts. It shows a dash when no run has finished.
- **Assets:** how many assets belong to the project.
- **Queue items:** items that are new or in progress, with done, failed and abandoned counts.

### Tabs

- **Workflows:** the project's workflows. **New workflow** (if you may author workflows) creates one. **Open in Studio** takes you to the workflow in [Workflow Studio](/help/workflow-studio). Rows also have Edit and Delete for people who may author workflows.
- **Assets:** the project's [assets](/help/assets).
- **Queues:** a link to the Queues tab of Runs, filtered to this project. Queues are managed there. See [queues](/help/queues).
- **Runs:** the project's [runs](/help/runs). Back from a run returns to this tab.
- **Members:** who belongs to the project and with which persona. See below.
- **AI keys:** the project's own AI provider keys. It shows if you may manage LLM settings. See below.
- **Usage:** the project's AI tokens and cost. It shows if you may view usage. See below.

## Shared: assets and queues for the whole tenant

The first row of the project list is **Shared**. It is not a project. It is the home of the assets that belong to no project (tenant defaults) and the queues that belong to no project. Open it to see two tabs:

- **Assets:** the tenant-wide [assets](/help/assets), with the same create, edit and delete controls as a project's Assets tab.
- **Queues:** a link to Execution > Runs > Queues showing only shared queues.

Anyone signed in can look at Shared. Creating, editing and deleting need the same permissions as for a project's own assets.

## Project members

Membership decides who can see a project and its workflows, runs, queues and assets. A person who is not a member does not see the project at all. A project you cannot see is reported as not found.

The **Members** tab lists each member's name and persona. If you are an Admin or an owner of the project, you also see the controls:

1. Choose a **User** from the tenant. People who are already members are not offered.
2. Choose the **Persona in this project**: Project Owner, Author, Approver, Viewer or Operator (an Operator runs and watches workflows but cannot edit or publish them). Admin cannot be a project persona.
3. Select **Add member**.

To remove someone, select **Remove** on their row and confirm. They can no longer see the project. Their account and other projects are not affected.

If you are not allowed, the server refuses and the tab shows an error: only an Admin or an owner of the project can change its members. A project must always keep at least one Project Owner, so removing or changing the last owner is refused with a message asking you to make someone else an owner first.

Workflow names are unique inside a project. The same workflow name can be used in different projects, and workflows that have no project are unique among themselves. Project names stay unique across the whole organisation. If a project name or a workflow name you choose is refused as not available (for a workflow: **That name isn't available here**), pick a different name. The message is deliberately generic: for privacy it never says whether, or where, the name is already used. Because the same workflow name can appear in more than one project, lists that cover several projects (Runs, Approvals, Environments, an agent's where-used list) show the project next to the workflow name. The Console never shows a change as done unless the server accepted it.

When you create a project, you become its Project Owner.

## If you see no projects

The page says **No projects to show**. You see only the projects you are a member of. Ask an Admin or the owner of the project to add you.

## AI keys and usage

The **AI keys** tab lists each AI provider with **Set** or **Not set**, the last four characters of the key, when it was last changed and how it is stored. Calls made for this project, including the AI chat in [Workflow Studio](/help/workflow-studio#ai-chat), use these keys, so their cost is counted against this project. A provider with no key here uses the tenant default key, unless your tenant requires project keys (see [Models](/help/models#require-project-keys)).

Keys are write-only. Paste a key and select **Set key** or **Replace**. It is saved and the field is emptied. You can never see or copy it afterwards. **Delete** removes it after you confirm. If the tab says key storage is not configured, setting a key is disabled until the server is set up (see [Models](/help/models#provider-keys)).

The **Usage** tab shows AI tokens (prompt and completion), cost in US dollars and the number of calls for a date range, by model or by user, with a total row. The default is the last 30 days and the most is 366. If you cannot see these tabs, your personas do not include the matching permission. An Admin or an owner of the project can manage its keys.

## Connections tab

A project's **Connections (N)** tab lists the connections this project can use. Connections are created once for the whole tenant (Configure > Connections); here you choose which ones this project uses and which of this project's logins each one signs in with.

The table shows the **Connection**, its **Type**, the login it **Signs in with** (a Credential asset, by name), the **Status** (**Approved**, **Waiting for approval**, **Change waiting for approval**) and **Used by** (for example *2 workflows* or *1 email intake*, or *Not used yet*). Each row has **Change login**, **Change data**, **Withdraw** and **Remove** where you may use them (project administrators and tenant administrators); **Remove** asks you to confirm and runs that start afterwards fail at the step.

**+ Use a connection** opens the same two-step form as the connection's own Projects tab, with this project already chosen: pick one of the connections not yet linked, then how the project signs in (an existing Credential asset, or **New login**, which becomes a Credential asset in this project and shows where your vault team stores it) and the data it can read. A second person approves the request before runs can use it. Someone who is not a project administrator is told so. See [Project connections](/help/project-connections).

A connection that this project does not list cannot be used by its workflows. A run step that names it fails with **This project cannot use** followed by the connection's name.

## Create a project

1. Select **New project**.
2. Enter a **Name** and, if you like, a description.
3. Select **Create project**. The new project opens.

If the name is already taken, the form says so.

## Edit a project

1. Select the project, then **Edit**.
2. Change the name or description and save.

## Archive a project

1. Select the project, then **Archive project**.
2. Confirm. The dialog explains what happens: the project leaves the project list and can no longer be selected. Its workflows, assets and queues are **not** deleted.

If archiving fails, an error message is shown on the page.

## Restore an archived project

An Admin or an owner of a project can bring it back.

1. On **All projects**, set the **Status** filter to **Archived**. Admins see every archived project. Owners see their own.
2. Select **Restore** on the project and confirm. The project returns to the list and can be selected again.

Restoring deletes nothing. If it fails, for example because you are not allowed, an error message is shown and the project stays archived.

## If you cannot see New project, Edit or Archive

Your personas do not include the permission to manage projects. The page then shows a note that it is read-only. See [Getting started](/help/getting-started#personas-and-what-each-can-do).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
