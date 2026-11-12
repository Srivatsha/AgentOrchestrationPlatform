# Projects

A **project** groups related workflows, assets, queues and runs, so a team can see its own work without the rest of the tenant's. Any signed-in user can look at projects. Creating, editing and archiving need the permission to manage projects.

## The Projects page

With no project chosen the page is **All projects**: it lists your projects, and you open one by selecting its name or by using the project picker at the top right of the page. The picker's address is `/projects/` followed by the project, so a link opens that project. The page then shows the selected project: its name and description, a row of totals, and four tabs. The tab is held in the page address (`?tab=`).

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
