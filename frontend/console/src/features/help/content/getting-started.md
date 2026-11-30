# Getting started

This guide explains Swyft, the agent orchestration console: where each area is, what you can do there, and what its statuses and messages mean. It describes what the Console does today. Anything not described here is not available yet.

## Sign in

Today the Console uses a development sign-in. You pick a **User** by name and email, then one of that user's **Tenants** by name, and the Console asks the platform's development token service for a session. No ids are shown or typed. There is no password check, so this sign-in is for development environments only. A production sign-in through your organisation's identity provider is planned, but it is not built yet.

1. Open Swyft. If you are not signed in you land on the **Sign in** page, which opens with the Swyft logo and name.
2. Choose a user from the **User** list. It shows each person's display name and email.
3. Choose a tenant from the **Tenant** list. It offers only the tenants that user belongs to, and is chosen for you when there is just one.
4. Select **Sign in**. You land on the Dashboard.

If the page says the dev sign-in is not available, this environment has turned the development token service off.

The user menu at the top right holds **Help**, the **Theme** choice and **Sign out**. Theme offers **System** (follow your device's light or dark setting, the default), **Light** or **Dark**. Your choice is remembered in this browser, and it applies as the page loads. Your session lives in the browser tab's memory, so reloading the page signs you out.

## Personas and what each can do

What you can see and do depends on your **personas**. A persona is a named set of permissions, and an administrator assigns personas to users. The Console hides links and buttons you cannot use. That is a convenience only: the server checks every request, and if it refuses one the Console shows the server's message.

These are the personas a new tenant starts with. Your tenant may have changed them: the **Personas** page always shows the real list.

- **Admin:** everything, including assigning and revoking personas, and seeing every project.
- **Project Owner:** everything except assigning and revoking personas, and archiving or unarchiving tools (only an Admin can do that).
- **Author:** view and start runs, cancel runs, build workflows in Workflow Studio, and manage queues and assets. An Author cannot promote a workflow or decide an approval.
- **Approver:** view runs and workflows, decide approvals, promote workflows, and approve connections (view only otherwise).
- **Operator:** run and watch workflows without building them: view workflows and runs (including each step's details), start and re-run runs, cancel runs, and manage queues. An Operator cannot build or promote workflows, decide approvals, manage connections, assets, users or personas.
- **Viewer:** view runs and workflows, and nothing more.

If a whole page has nothing you are allowed to do, it says so with a short read-only note. If a link you expect is missing from the left navigation, you do not hold the permission it needs. The [glossary](/help/glossary) lists every permission.

## Tenants and projects

A **tenant** is your organisation's private space on the platform. You only ever see the data of the tenant you are acting in, and its name is shown in the header.

### Switching tenant

If you belong to more than one tenant, the tenant name at the top right of the header, next to the environment name, is a menu. It lists only the tenants you belong to, with your personas in each, and marks the current one. Choose another tenant to act in it. The Console then drops the project scope (it lives in the page address) and anything loaded for the previous tenant, and takes you to the Dashboard. What you can see and do follows your personas in the tenant you chose, so a link or button you had in one tenant may be missing in another. Your session stays signed in; only a page reload signs you out. If you belong to just one tenant, the header shows its name and no menu.

A **project** groups related workflows, assets, queues and runs.

- The **project picker** appears on the Dashboard, Projects and Queues pages and in the Workflow Studio toolbar. Runs and Environments have their own **Project** filter. Every one offers an explicit **All projects** choice, and nothing is selected for you.
- Your choice is held in the page address (`?projectId=`), not in your browser, so a link, a reload or Back restores the same view and you can share the link. Moving to another page from the menu starts at **All projects** again.
- **All projects** shows every project you can see. That is the projects you are a member of, or all of them if you are an Admin. If you are not a member of any project, ask an Admin or a project owner to add you.

See [Projects](/help/projects) for creating and managing projects.

## Finding your way around

The left navigation has five groups.

- **Overview:** [Dashboard](/help/dashboard).
- **Build:** [Workflow Studio](/help/workflow-studio).
- **Release:** [Environments](/help/environments).
- **Execution:** [Runs](/help/runs) (its **Queues** tab holds the [queues](/help/queues)) and [Approvals](/help/approvals).
- **Configure:** [Projects](/help/projects) (a project's [assets](/help/assets) are on its tabs, and tenant-wide ones are under **Shared**), [Personas](/help/personas) and, for Admins, [Users](/help/users).

Each page has a small **?** beside its title. It opens the part of this guide that explains that page. **Help** in the user menu and the footer **Docs** link open this guide too.

The header is a red band with a gold line beneath it, the same in light and dark. It shows the Swyft logo and name on the left (select it to go to the Dashboard). The header also shows the environment name (for example Dev) and the tenant menu, both at the top right. The footer shows the Console's version and build.

## Using this guide

- Use the contents on the left to move between pages, and the search box to find a page or heading by its title.
- Every heading can be linked to directly, for example `/help/runs#cancel`.
- Print a page with your browser's print command. The navigation is left out of the printout.
