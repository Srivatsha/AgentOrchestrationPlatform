# Access

**Configure > Access** is the one place for who may do what in your tenant. It has three tabs: **People** (who holds which role), **Roles and permissions** (what each role allows) and **Approval rule** (whether a second person must approve). A **role** is a named set of permissions, such as Approver or Viewer. A user gets what their roles allow, and the Console shows only what you are allowed to do.

Everyone signed in can open Access. Seeing the people, their email and status, and changing roles all need the permission to manage roles (the Admin role has it).

The server is the authority. The Console hides what you cannot do as a convenience, and the server checks every request again, so a change to your roles applies on your next request. The Console reads your permissions when you sign in, so you may need to sign in again before it shows buttons you have just been given.

The tab is kept in the address (`?tab=people`, `?tab=roles` or `?tab=approvals`). Older bookmarks to the former Users page and role pages still land here.

## People

A compact grid: a row for each person, a column for each role, and a checked box where the person holds the role. For an Admin each row also shows the person's **email** (small, under the name) and a **Status** column: **Active** means the person holds at least one role, **No role** means they can sign in but can do nothing yet. Nobody else sees email or status.

Use **Search users** to narrow the rows (Admins can search by name or email). Lists show 25 rows at a time. Under the grid, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

The roles a tenant starts with are Admin, Project Owner, Author, Approver, Operator and Viewer. The Approver role can also approve connections (it can open Configure > Connections to view and approve them, not to change them). See [Getting started](/help/getting-started#roles-and-what-each-can-do).

### Assign or revoke a role

If you hold the permission to manage roles, each cell on **People** is a button.

1. Select an empty cell to give that person the role. It takes effect at once.
2. Select a checked cell to take the role away. A confirmation asks first, because the change takes effect immediately. The button is red for the same reason.

The server refuses a change it does not allow, and the page shows its message above the grid. If you are not allowed, it says so. If the person is the **last Admin**, it says the tenant must keep at least one Admin, and nothing changes: make someone else an Admin first. The page never shows success unless the server accepted the change.

### Access to projects is separate

A role says what a person may do. Being a **member of a project** says which projects they can see. A person with no project membership sees no projects, except Admins, who see all. Add people to a project on its [Members tab](/help/projects#project-members).

## Roles and permissions

A read-only grid: a row for each permission, a column for each role, and a check where the role grants it. Permissions sit in groups by area (Admin, Agents, AI models, Approvals and so on); select a group's name to collapse or expand it, and the number beside it is how many permissions it holds. Each row shows a readable label such as "Publish agents" with the permission code in small grey text beneath. The **Level** column says whether a permission applies to the whole **Tenant** or to a **Project** (runs, queues, assets, project members and AI keys are Project level). Use the **Level** filter (All, Tenant, Project) and **Search permissions** (by label or code) to narrow the rows. Levels follow today's rules; separate Tenant Admin and Project Admin permissions come later. Permissions cannot be changed here yet. The [glossary](/help/glossary#permissions) explains each code.

### Permissions for AI settings

Two permissions control the AI model settings. **llm.settings.manage** opens [Models](/help/models) and lets you set or delete AI provider keys: Admins for the whole tenant, Project Owners for their own projects. Changing the routing table and the tenant's default keys also needs the Admin role. **usage.view** shows AI usage (tokens and cost) on a project's Usage tab and on Models. Admins and Project Owners (for their own projects) hold both.

## Approval rule

The third tab, **Approval rule**, holds one tenant-wide switch: **Require a second person to approve**. It is on by default.

- **On:** the person who made a connection, a project link, a tool, an agent version or a promotion cannot approve or publish it. Any one other person who holds the right to approve can.
- **Off:** the maker may approve their own item. Each such approval is recorded in the audit trail as self-approved, and the item says **Approved by you (a second person is not required in this tenant)**.
- Only a tenant Admin can change it; everyone else sees the switch greyed out with a note. Turning it **off** asks you to confirm first, because it removes the second pair of eyes. Turning it on takes effect at once.
- It applies everywhere an approval is needed: connections (with their first project link), project links, tools, agent versions and promotion. Whether an item needs an approval at all is unchanged: for example a read-only tool with no login needs none.

## Take care

Roles are the most sensitive setting in the Console. The page carries a reminder: every grant and revoke is validated by the real server-side permission model, not by the page.

## If you cannot change anything

The People tab shows a read-only note: you can view roles, but yours do not allow assigning or revoking them. Ask an Admin. If you are not an Admin you do not see the list of people at all.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
