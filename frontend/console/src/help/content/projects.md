# Projects

A **project** groups related workflows, assets, queues and runs, so a team can see its own work without the rest of the tenant's. Any signed-in user can look at projects. Creating, editing and archiving need the permission to manage projects.

## The Projects page

With no project chosen the page is **All projects**: it lists your projects, and you open one by selecting its name or by using the project picker at the top right of the page. The picker's address is `/projects/` followed by the project, so a link opens that project. The page then shows the selected project: its name and description, a row of totals, and up to six tabs. The tab is held in the page address (`?tab=`).

### Totals

- **Workflows:** how many workflows the project has.
- **Run success rate:** completed runs out of completed plus failed, with both counts. It shows a dash when no run has finished.
- **Assets:** how many assets belong to the project.
- **Queue items:** items that are new or in progress, with done, failed and abandoned counts.

### Tabs

- **Workflows:** the project's workflows. **New workflow** (if you may author workflows) creates one. **Open in Studio** takes you to the workflow in [Workflow Studio](/help/workflow-studio). Rows also have Edit and Delete for people who may author workflows.
- **Assets:** the project's [assets](/help/assets).
- **Queues:** the project's [queues](/help/queues).
- **Runs:** the project's [runs](/help/runs). Back from a run returns to this tab.
- **AI keys:** the project's own AI provider keys. It shows if you may manage LLM settings. See below.
- **Usage:** the project's AI tokens and cost. It shows if you may view usage. See below.

## AI keys and usage

The **AI keys** tab lists each AI provider with **Set** or **Not set**, the last four characters of the key, when it was last changed and how it is stored. Calls made for this project, including the AI chat in [Workflow Studio](/help/workflow-studio#ai-chat), use these keys, so their cost is counted against this project. A provider with no key here uses the tenant default key, unless your tenant requires project keys (see [Models](/help/models#require-project-keys)).

Keys are write-only. Paste a key and select **Set key** or **Replace**. It is saved and the field is emptied. You can never see or copy it afterwards. **Delete** removes it after you confirm. If the tab says key storage is not configured, setting a key is disabled until the server is set up (see [Models](/help/models#provider-keys)).

The **Usage** tab shows AI tokens (prompt and completion), cost in US dollars and the number of calls for a date range, by model or by user, with a total row. The default is the last 30 days and the most is 366. If you cannot see these tabs, your personas do not include the matching permission. An Admin or an owner of the project can manage its keys.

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

## If you cannot see New project, Edit or Archive

Your personas do not include the permission to manage projects. The page then shows a note that it is read-only. See [Getting started](/help/getting-started#personas-and-what-each-can-do).
