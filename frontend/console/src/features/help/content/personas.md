# Personas

A **persona** is a named set of permissions, such as Approver or Viewer. A user gets what their personas allow, and the Console shows only what you are allowed to do. This page shows who holds which persona and what each persona grants. Seeing the users needs the permission to manage personas. Assigning and revoking needs the permission to manage personas. The [Users](/help/users) page is the other place to do it.

The server is the authority. The Console hides what you cannot do as a convenience, and the server checks every request again, so a change to your personas applies on your next request. The Console reads your permissions when you sign in, so you may need to sign in again before it shows buttons you have just been given.

## The two tabs

**Users and personas** is a compact grid: a row for each user (name, with the email small underneath), a column for each persona, and a checked box where the user holds the persona. Use **Search users** to narrow the rows. The personas a tenant starts with are Admin, Project Owner, Author, Approver, Operator and Viewer. The Approver persona can also approve connections (it can open Configure > Connections to view and approve them, not to change them). See [Getting started](/help/getting-started#personas-and-what-each-can-do).

**Personas and permissions** is a read-only grid: a row for each permission, a column for each persona, and a check where the persona grants it. Permissions sit in groups by area (Admin, Agents, AI models, Approvals and so on); select a group's name to collapse or expand it, and the number beside it is how many permissions it holds. Each row shows a readable label such as "Publish agents" with the permission code in small grey text beneath. The **Level** column says whether a permission applies to the whole **Tenant** or to a **Project** (runs, queues, assets, project members and AI keys are Project level). Use the **Level** filter (All, Tenant, Project) and **Search permissions** (by label or code) to narrow the rows. Levels follow today's rules; separate Tenant Admin and Project Admin permissions come later. Permissions cannot be changed here yet. The [glossary](/help/glossary#permissions) explains each code.

## Permissions for AI settings

Two permissions control the AI model settings. **llm.settings.manage** opens [Models](/help/models) and lets you set or delete AI provider keys: Admins for the whole tenant, Project Owners for their own projects. Changing the routing table and the tenant's default keys also needs the Admin persona. **usage.view** shows AI usage (tokens and cost) on a project's Usage tab and on Models. Admins and Project Owners (for their own projects) hold both.

## Assign or revoke a persona

If you hold the permission to manage personas, each cell on **Users and personas** is a button.

1. Select an empty cell to give that user the persona. It takes effect at once.
2. Select a checked cell to take the persona away. A confirmation asks first, because the change takes effect immediately.

The server refuses a change it does not allow, and the page shows its message above the grid. If you are not allowed, it says so. If the person is the **last Admin**, it says the tenant must keep at least one Admin, and nothing changes.

## Approval rule

The third tab, **Approval rule**, holds one tenant-wide switch: **Require a second person to approve**. It is on by default.

- **On:** the person who made a connection, a project link, a tool, an agent version or a promotion cannot approve or publish it. Any one other person who holds the right to approve can.
- **Off:** the maker may approve their own item. Each such approval is recorded in the audit trail as self-approved, and the item says **Approved by you (a second person is not required in this tenant)**.
- Only a tenant Admin can change it; everyone else sees the switch greyed out with a note. Turning it **off** asks you to confirm first, because it removes the second pair of eyes. Turning it on takes effect at once.
- It applies everywhere an approval is needed: connections (with their first project link), project links, tools, agent versions and promotion. Whether an item needs an approval at all is unchanged: for example a read-only tool with no login needs none.

## Take care

Personas are the most sensitive setting in the Console. The page carries a reminder: every grant and revoke is validated by the real server-side permission model, not by the page.

## If you cannot change anything

The page shows a read-only note: you can view personas, but yours do not allow assigning or revoking them. Ask an Admin.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
