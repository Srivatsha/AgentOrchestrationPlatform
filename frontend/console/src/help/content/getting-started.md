# Getting started

This guide explains the Console: where each area is, what you can do there, and what its statuses and messages mean. It describes what the Console does today. Anything not described here is not available yet.

## Sign in

Today the Console uses a development sign-in. You enter a **User ID** and a **Tenant ID** and the Console asks the platform's development token service for a session. There is no password check, so this sign-in is for development environments only. A production sign-in through your organisation's identity provider is planned, but it is not built yet.

1. Open the Console. If you are not signed in you land on the **Sign in** page.
2. Enter the user ID and tenant ID your administrator gave you.
3. Select **Sign in**. You land on the Dashboard.

Use **Sign out** in the user menu at the top right to end the session. Your session lives in the browser tab's memory, so reloading the page signs you out.

## Personas and what each can do

What you can see and do depends on your **personas**. A persona is a named set of permissions, and an administrator assigns personas to users. The Console hides links and buttons you cannot use. That is a convenience only: the server checks every request, and if it refuses one the Console shows the server's message.

These are the personas a new tenant starts with. Your tenant may have changed them: the **Personas** page always shows the real list.

- **Admin:** everything, including assigning and revoking personas.
- **Project Owner:** everything except assigning and revoking personas.
- **Author:** view and start runs, cancel runs, build workflows in Workflow Studio, and manage queues and assets. An Author cannot promote a workflow or decide an approval.
- **Approver:** view runs and workflows, decide approvals, and promote workflows.
- **Viewer:** view runs and workflows, and nothing more.

If a whole page has nothing you are allowed to do, it says so with a short read-only note. If a link you expect is missing from the left navigation, you do not hold the permission it needs. The [glossary](/help/glossary) lists every permission.

## Tenants and projects

A **tenant** is your organisation's private space on the platform. You only ever see your own tenant's data, and its name is shown in the header.

A **project** groups related workflows, assets, queues and runs.

- The **project picker** in the header appears on the Projects and Workflow Studio pages. The project you pick there is remembered in your browser, and the Dashboard's run cards follow it.
- Pages such as Runs and Environments have their own **Project** filter with an explicit **All projects** choice. That choice is held in the page address, so you can share the link.
- **All projects** shows everything in your tenant.

See [Projects](/help/projects) for creating and managing projects.

## Finding your way around

The left navigation has five groups.

- **Overview:** [Dashboard](/help/dashboard).
- **Build:** [Workflow Studio](/help/workflow-studio).
- **Release:** [Environments](/help/environments).
- **Execution:** [Runs](/help/runs), [Approvals](/help/approvals) and [Queues](/help/queues).
- **Configure:** [Projects](/help/projects), [Assets](/help/assets) and [Personas](/help/personas).

Each page has a small **?** beside its title. It opens the part of this guide that explains that page. The header **Help** link and the footer **Docs** link open this guide too.

The header also shows the environment name (for example Dev). The footer shows the Console's version and build.

## Using this guide

- Use the contents on the left to move between pages, and the search box to find a page or heading by its title.
- Every heading can be linked to directly, for example `/help/runs#cancel`.
- Print a page with your browser's print command. The navigation is left out of the printout.
