# Project connections

A **connection** is a destination: one server and database, one site or one mailbox, approved once for the whole tenant. A **project link** says that one project may use that connection, with which **login** and which **data**. This page explains how a run picks its login, what to do when a project cannot use a connection, and where to manage links.

## The idea

1. A **connection** is the destination, approved once (see [Connections](/help/connections)).
2. A **login** is a **Credential asset**, shared by the tenant or belonging to one project. It points to a vault entry; **the platform never takes a user name or a password**. Your vault team stores the login in the vault, and it is read from there only at the moment a run needs it; it is never stored in the platform database, shown, logged or audited.
3. One Credential asset can serve several connections. Pickers offer only assets of a **kind** that fits the connection.
4. A **project link** joins one project to one connection. It has a login and a data scope: **everything this connection offers**, or **only what is picked**. With picked items, something added to the connection later is **not** given automatically: items added later are not given to the project until its link is changed. The items you can pick are the **approved** tables, views and **queries** of the connection; queries and items still waiting for the connection's approval are listed, greyed out with **(waiting for approval)**, and cannot be picked yet. A picked query is a tool for a **Run tool** step: its inputs are filled from bindings (see [Run a tool as a step](/help/run-a-tool-as-a-step)). **Editing an approved query makes a new query**, so a project that picked the old one needs **Change data**. The approver of a link sees each picked item's description and, for a query, what it reads.
5. Linking a project, changing its login and changing its data are each **approved by a second person** (never the person who asked, unless your tenant has turned off **Require a second person** under Personas > Approval rule). A link requested in the Add connection wizard is approved together with the connection, in one Approve. The approver sees every other place the login already reaches.
6. Agents, tools and workflows name only the connection. Nothing about a login is inside an agent, so publishing an agent again is never needed.

## How a run picks the login

One published agent, two projects, two logins:

| Run in project | Same agent, same connection | Signs in as |
| --- | --- | --- |
| Accounts Payable | Data Fetcher v3 uses ERP database | AP service account |
| Vendor Onboarding | Data Fetcher v3 uses ERP database | Onboarding reader |
| Customer Onboarding | Data Fetcher v3 uses ERP database | Not linked: the step fails |

For each step that uses a connection, the platform does this:

1. **The step** names only the connection (for example ERP database).
2. **The platform looks up** the running project plus the connection and finds that project's **approved** link. With no link, the step fails (see below).
3. **The link's Credential asset** points to the vault entry. The values are read from the vault at that moment.
4. **The login is used only at the approved destination** of the connection, for example `erp-sql.corp.local`, database `ErpMain`, exactly as approved on the connection. A login can never be pointed at another host.

A workflow that is not in any project uses the link for **Workflows outside a project**, which a tenant administrator manages.

## This project cannot use a connection

A step fails with a plain message in these cases. The step is not retried and the AI model is not asked to fix it, because only a person can:

- **This project cannot use** followed by the connection's name. The project has no approved link to the connection. A project admin links it on the connection's **Projects** tab (or the project's **Connections** tab, **+ Use a connection**), and a second person approves it. Then run again.
- **This project's link to** the connection **does not allow** the named table, view or operation. The link is **Only what I pick** and that table, view or operation is not ticked. Use **Change data** on the link; a second person approves the change.
- **The login** followed by a login name **is not in the vault yet. Ask your vault team to store it at** a vault entry name. The link and its login were approved, but nobody has stored the login in the vault yet (or it was removed). Give the entry name to your vault team; the **Check the vault now** button on the login shows when it is there. Then run again. A mailbox intake in this state pauses with *The mailbox login is not in the vault yet. Ask your vault team to store it, then start the intake again.*
- **This project's login for** the connection **was replaced on the connection; a project admin must choose a login again.** The connection's own login was changed in a new approved version, so links that used the old login stopped. Use **Change login** on the link and pick a login again.

An **email intake** whose project is not linked to its mailbox connection is paused with *This project is not linked to this mailbox connection (or its login was replaced). A project admin can link it on the connection's Projects tab.* Creating or starting such an intake gives the same message.

## Sending email

A mailbox link has a **This project may** block: **Read email** (always part of a mailbox link) and **Send email**. Same as picking tables for a database link, the project gets only what is ticked. Ticking **Send email** needs the connection itself to be approved for sending (see [Connections](/help/connections#mailbox-connections-sending-email)); otherwise the request is refused with a plain sentence. Changing it is a new revision of the link, approved by a second person like any other link change; the approver sees **May send email** and what it was before. Removing the permission needs no approval.

A **Send email** step names the connection, and the run's project picks the link. With no approved link, or a link that does not allow sending, the step fails with *This project is not allowed to send from* the connection's name. The message is sent with this project's own login, issued for that one send and only for the SMTP server the connection was approved for. See [Send an email from a workflow](/help/send-an-email).

## Changing a link

- **Change login** keeps the data as it is. It asks for a login only, then **Submit for approval**. If you want to change the data too, choose **Also change the data** to go on to the data step.
- **Change data** starts from what the link allows now: the items already allowed are ticked. Untick or tick what you want, then **Submit for approval**.
- **This connection no longer signs in with that login. Pick a different login.** You chose a login that the connection stopped using (its own login was replaced). Choose another login and send the request again.

## New login, and the vault

**+ Link a project** and **+ Use a connection** can create a login on the spot: choose **New login**, then fill in **Name**, **Kind** (only the kind this connection accepts: **Username and password** for SQL Server, Browser and an IMAP mailbox; **Microsoft 365 app** for a Microsoft 365 mailbox) and **Belongs to** (**This project**, or **Shared** where your permissions allow it). **Create login** only makes the pointer: the platform writes nothing to the vault and there is no box for a user name or a password. The dialog then says **Store this login in your vault at** a vault entry name, with a **Copy** button, and lists the **fields** to store (for example *fields: username, password*). Your vault team stores it there. The new login is selected for you, and you can request the link straight away.

Each login in the picker shows its **vault status**: **In the vault**, **Not in the vault yet**, **Not checked yet** (**Checking...** while a check runs) or **Could not check**. **Check the vault now** asks again; it only asks whether the entry exists, never what it holds. If you ask too often, the page shows the sentence the server sends. A link can be requested and approved before the login is stored, but runs fail until it is. For local development, run `scripts\dev-add-vault-login.ps1` with the entry name (see `docs/local-development.md`).

## The project's login must be read-only

A project's login must meet the same rule as the connection's own login: it can read and nothing more. On a SQL Server connection the approval panel shows a **login line**: **Login: read-only (checked ...)**, **Login: can change data (checked ...)**, **Login: could not be checked fully (checked ...)** or **Login: not checked yet**. **Check this login** asks a runner to sign in with the project's login and see what it is allowed to do; the button reads **Checking the login...** until it finishes. It never changes anything in your database.

- **Approve is off** while the login can change data, could not be checked fully or has not been checked. The panel says: *This project's login can change data. Ask your DBA for a read-only login, then check the login again.* Ask your DBA for a read-only login, change the link to use it, and check again. If someone approves at the same moment, the server refuses with the same sentence.
- **The button may be off** with a reason: *Another check or test is running on this connection. Try again in a minute.*, *The connection must be approved first.*, *This request has no login to check.* or *The connection is archived.* Too many checks in a short time are refused; wait a few minutes.
- **A connection that is not a database** (a mailbox or browser) shows no login line and no button.
- **Links that existed before this check** keep running, but any change to them needs a read-only check before it can be approved.

## Troubleshooting: a link I cannot approve

The approval panel can show several of these at once. Work through them in order:

1. **"You cannot approve your own request."** A second person must approve. Sign in as someone else with the approve permission (in the demo, **Maya Approver**).
2. **"This project's login for this connection is not in the vault yet, so nothing was run."** The login is only a pointer, and nothing is stored at its vault entry yet. Open the login (Projects > the project > assets, or the link's **Signs in with** login) to see its **vault entry name**, for example `credentials/<tenant>/relational/customer-onboarding-demolab`, and ask your vault team to store a **read-only** login there. For local development, run `scripts\dev-add-vault-login.ps1 -EntryName <that name>`. A side-port app reads the vault file of the folder it was started from, so store it in that folder's `scripts\.logs`.
3. **"This project's login can change data..."** with Approve off. This also shows while the login has not been checked. Click **Check this login** once the login is stored. It must come back **read-only** before Approve turns on. If it says the login can change data, ask your DBA for a read-only login (in the demo lab, `demolab_reader`), store that one at the same entry, and check again.
4. **Approve.** After approval, runs in that project sign in with that login.

If the project does not really need the connection, **withdraw** the request instead (the person who asked, or a tenant Admin).

## What takes effect when

- **A change waits for approval.** While a new login or new data waits for a second person, runs keep using the current approved login and data. Nothing changes until it is approved.
- **Approval applies to runs that start afterwards.** A call already in progress is not interrupted.
- **Removing a link stops new calls.** Runs that start after **Remove** fail at the step. A login already handed to a call that is running, or a browser already signed in, lasts until that call or run ends. Removing needs no approval, because it only takes access away. The login itself is not deleted.
- **Links that existed before** were created for you from current use and marked **carried over**, so nothing stopped working. They issue exactly the login that was used before. Review them on each connection's Projects tab and remove any you do not want.

## Where to manage links

- **A connection's Projects tab** (Configure > Connections): every project linked to it, with **+ Link a project**, **Change login**, **Change data**, **Withdraw** and **Remove**.
- **A project's Connections tab** (Configure > Projects): the connections the project uses, with **+ Use a connection**.
- **Approvals > Project links**: requests waiting for a second person, for people who can approve connections.
- **A Credential asset's view** (Assets > **View**): the connections and links a login signs in to, and the login's vault status with **Check the vault now**. (There is no Replace password: change the login in the vault.) Where it is used is shown to members of the asset's project and tenant administrators for a project login, and, for a shared login, to people who hold assets.manage, connectors.manage or connectors.publish and to tenant administrators; everyone else sees **You do not have access to where this login is used.** A link of a project you cannot reach shows as **Another project**.

## Who can do what

- A **project admin** (a Project Owner of the project, or a tenant administrator) requests and changes links for that project. Only a tenant administrator manages **Workflows outside a project**.
- A person who can **approve connections** approves links. The person who asked cannot.
- People who can manage connections see every project's link on a connection's Projects tab, with the project name and login name. Someone who can manage connections but cannot reach a project sees its name and **Project login**, and no buttons.
- Nobody, at any step, types or sees a user name or password in the Console. The Credential asset view says **Never shown**; its vault status says only whether the entry exists.

See also [Connections](/help/connections), [Add a connection](/help/add-a-connection), [Assets](/help/assets), [Approvals](/help/approvals) and [Projects](/help/projects).
