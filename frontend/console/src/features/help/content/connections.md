# Connections

A **connection** binds a [connector definition](/help/connectors) to a real service: a base URL, the definition's parameters and the **name** of a credential. You find connections in **Configure > Connections** (visible to tenant and project administrators, and to anyone who can approve connections, such as the Approver persona). A user who can approve but not manage connectors sees the list, each connection and its approval panel with **Approve**, and nothing that changes a connection.

**To add a new connection, use [+ Add connection](/help/add-a-connection)**, the wizard for every type: REST API, SQL Server, Mailbox and Browser (website). It creates the definition for you and needs only one approval. The list shows each connection's name, type, target, status and tools.

**Logins.** A connection that signs in uses a **login by name**. **The platform never takes a user name or a password.** The wizard's **Sign-in** step lets you pick a saved login or create one (**New login**: a name and a kind). Creating a login only makes a pointer; the page then shows the **vault entry name** (with a **Copy** button) and the **fields** to store, and your vault team stores the login there. Each login shows its **vault status** (**In the vault**, **Not in the vault yet**, **Not checked yet**, **Could not check**) and **Check the vault now**. The same login can serve several connections, and each saved login shows **used by N connections**. To change a login, change it in the vault: there is no Replace password. A login replaced under an approved connection before that was retired still shows **Login replaced [date and time] by [name]** next to its details. To name a login for a **Credential asset**, see [Assets](/help/assets).

## Create from an existing definition (older flow)

Connections that use a shared, already published definition can still be created with **New connection from a definition**, and connections made that way keep working. It asks for:
- the **definition** (only published definitions are offered),
- the **base URL**,
- the **parameters** the definition asks for (required ones are marked),
- the **credential target type** and **credential scope name**: names of a credential held by the Credential Broker. The secret lives in the vault, never here, and scope names are bound to your tenant (letters, digits and inner hyphens, 1 to 40 characters). Fill in both or neither,
- **Max records per call**, from 1 to 1,000. See [Results and artifacts](/help/connector-results).

## Versions

A connection keeps numbered **versions**. Exactly one can be **Active**: that version is the one tools use. A new version starts as a draft. One **status line** under the connection's name says where things stand, for example *Active v1 · in use by tools · your changes become v2 when you save*, or *Draft v2 saved · v1 stays in use until a second person activates it*. The version table is on the **History** tab.

An open connection is a page of its own. A **breadcrumb** (*Agent Hub / Connectors / Connections / the connection's name*) takes you back. One white header holds the name, a **status chip** (*Active · v1*, *Draft v2 · waiting for approval*, *Not active yet*, *Archived*), a one-line summary and the actions at the right. The sections are one flat row of underline tabs hanging off the header, like a project page: **Settings**, **Readable items** (**Data (N)** on a SQL Server connection), **Tools**, **Projects (N)**, **Approval**, **Test**, **History** and **Advanced** (a mailbox connection has **Settings**, **Email intake**, **Projects**, **Approval**, **Test**, **History** and **Advanced**). **Projects** shows only to people who can manage or approve connections, once the connection is approved; **Approval** shows for a connection made with the wizard. **Settings** holds the name and description (**Save name**) and **Where it connects** (the details, with **Save as next version**). **Readable items** lists what the connection can read; on a SQL Server connection **Data** does the same and lets you add tables and write queries (see below). **Approval** shows what an approver decides on; the settings before and after, and the whole generated definition, are closed until you open them. **History** lists the versions. An older link that opens `details` goes to **Settings**. A **Details** card beside the tabs shows the status, since when it has been active, which tools and projects use it, the type, the connection ID (it never changes) and when it was created. A button that is not available says why when you hover it:

- **Save draft** stores your changes as a draft version.
- **Activate version N** makes the draft the Active version. While your tenant requires a second person, the author of a version cannot activate it: **Another person with publish rights must activate this revision.** A connection made with the wizard is not activated this way: it is **submitted for approval** and approved once, together with its generated definition (see [Add a connection](/help/add-a-connection)).
- **Discard draft** removes the draft after you confirm.
- **Continue setup** reopens a wizard-made draft in the wizard at **Discover** (at **Review** for a Browser connection); **Withdraw submission** (in the approval panel) takes a pending submission back to a draft. You do not need to withdraw before submitting again: submitting again after Discover replaces your own waiting submission. See [Add a connection](/help/add-a-connection).
- **Archive connection** asks you to confirm. Tools that use an archived connection stop running.

If a connection has no Active version, the status line says *Not active yet*, and no tool can run against it.

**Changing a live SQL Server connection.** On the **Settings** tab, **Edit (new draft)** lets you change the details and the database login of an Active SQL Server connection. Saving creates the **next draft revision**; the Active revision is untouched and keeps serving tools. The draft is tested and submitted for approval like a new connection, and it replaces the live revision only when a second person approves it. A login goes only to the server of a revision a second person approved, so a changed server or login needs approval again before the live revision changes (see [Where a credential goes](/help/add-a-connection#where-a-credential-goes)). Once the connection is approved, the **Tools** tab can **Generate draft tools** for its tables and views.

## Data: tables, views and queries (SQL Server)

On a SQL Server connection the **Readable items** tab is replaced by **Data (N)**. It lists everything agents and workflow steps may read from this connection. Each row has a **Name agents and steps see**, a **Kind** (**Table**, **View**, **Indexed view**, **Materialized view** or **Query**; an older table with no recorded kind says **Table or view**), what it **Reads from**, its **Inputs** (a query's @names with their types) and a **Status**:

- **Approved**: a second person approved it with the connection. Only approved items can be used by projects, tools and agents.
- **Draft**: saved, not yet submitted for approval.
- **Waiting for approval**: submitted; it is approved together with the connection.
- **Removed when approved**: taken out of the draft. It stays in use until the connection is approved, and **tools pinned to an earlier version keep running it; archive the tool or change the links to stop it.**

**+ Add tables or views** runs Discover (the test runner lists what the login can read), shows each object with its kind, marks the ones the connection already has and adds the ones you tick to the draft. **+ Write a query** opens the query editor. The row actions are **Edit** (for a query), **Remove** (after you confirm) and **Make a tool** (opens the **Tools** tab with that item ticked; offered for approved items). Without permission to manage connectors, and for an older connection that uses a shared definition, the tab is read-only (the second has a link to the definition screen). Changes are saved to the connection's draft and approved together with the connection: submit it with **Submit for approval**, and a second person approves it on the **Approval** tab.

### Write a query

A query is one **SELECT** that reads data, with named inputs written @name, for example `SELECT InvoiceId, Amount FROM dbo.invoices WHERE VendorId = @vendorId`.

- Give it a **Name** and **What it returns (for agents)**. An agent reads the description to decide when to use the query.
- **Inputs found in the query** lists every @name. For each, choose its type in words (**whole number**, **number**, **text**, **true or false**, **date**, **date and time**, **ID**), whether it is **required**, and a **test value** (only used for the test run).
- The **Checks** card ticks or crosses four lines as you type: one read statement with no changes to data; only declared inputs used; reads only tables and views of this database (two-part names such as `dbo.invoices`); no comments. The query is checked on the server without touching the database. **Reads from** lists the tables and views the query uses.
- **Do not put passwords or other secrets in a query; approvers and developers can read it.**
- **Run test** runs the query once with your test values and shows **Test result: N rows in M ms** with the columns and at most 10 rows (long values are cut; columns that cannot be shown say **(not shown)**). It is **tested with this connection's approved login**, so it works only after the connection has been approved once: before that the editor says **Query tests run after the connection is approved.** A test is read-only and always rolled back. The test values and rows stay on the page only: they are not saved, and they are gone when you close the editor.
- If the test finds that the login can write, it says **This login can write. Queries are still read-only, but ask for a read-only login.**
- **Output columns** are filled from the test. Mark a column **sensitive** to hide its values in test results and from logs; run the test again to see it masked. You can also add columns by hand.
- **Save to the draft** stores the query. **Cancel** closes without saving.

**Editing an approved query makes a new version of it.** The editor says so before you save: *Saving makes a new version of this query. Projects that picked the old one need a link change, and tools must be regenerated.* The reason is that a project link or a tool grants a name, and a name always means the same query.

### Approving a connection with queries

The **Approval** tab lists the data changes in plain words: each added or changed query with its name, description, the **full SQL** (read-only), its inputs with types, its output columns, what it reads and **Test-run: yes, [when]** or **Not test-run**; a table that gains columns (*Adds columns X to Y, which N project links picked*); and each removed item with the tools still pinned to it. The whole generated definition stays closed below.

**Approval is refused while the login can change data, or has not been checked.** The approver sees *This connection's login can change data. Ask your DBA for a read-only login, then check the login again.*, and **Approve** is unavailable. There is no box to tick to accept it. Check the login again on the **Test** tab once your DBA has given the connection a read-only login. Approval is also refused when a query or table reuses a name that was once used for something different.

## Projects: which projects can use a connection

A connection is the **destination**: one server and database, one site or one mailbox, approved once. Since project links, a project can use a connection only when it has an **approved link** to it. Each link names the project's own **login** (a Credential asset, shared or the project's own) and the **data** that project may read. Workflows and agents still name only the connection; the platform chooses the login from the project the run is in. See [Project connections](/help/project-connections) for how a run picks the login and what to do when a project is not linked.

The **Projects (N)** tab (shown to people who can manage or approve connections, once the connection is approved) lists every project linked to this connection:

- **Project**, with **Workflows outside a project** as a row like any other (only a tenant administrator can request that one). A link that existed before project links were introduced shows **carried over**: it was created for you from current use, so nothing stopped working, and you can review or remove it here.
- **Signs in with**: the login by name, **project asset** or **shared asset**, and what data the link allows (**Everything the connection offers** or **Only N picked items**). Nobody sees a user name or password.
- **Status**: **Approved**, **Waiting for approval** (a new link) or **Change waiting for approval** (the approved login and data stay in force until the change is approved).
- **Actions**, each shown only when you may do it: **Change login**, **Change data**, **Review** (for an approver), **Withdraw** (takes your waiting request back, after you confirm) and **Remove** (after you confirm: the project can no longer use the connection, and runs that start afterwards fail at the step; the login itself is not deleted).

**+ Link a project** opens a two-step form. Step 1 picks the project (projects not yet linked) and how it signs in: **Use a Credential asset** (only logins of a kind that fits this connection are offered) or **New login** (a **Name**, the **Kind** this connection accepts and **Belongs to** this project or Shared; it becomes a Credential asset, and the form then shows where your vault team stores it, with **Copy** and the fields; no user name or password is typed in the Console). Step 2, **Data it can read**, is **Everything this connection offers** or **Only what I pick**. Each item shows its kind (**Table**, **View**, **Query**). Items that are still waiting for the connection's approval are shown greyed out with **(waiting for approval)** and cannot be picked yet. A card, **In a workflow**, says how a picked query shows up: as a tool for a **Run tool** step whose @inputs are filled from bindings. Items added later are **not** given to a project that picked items until its link is changed. A connection with no separate data to pick (a browser or mailbox) skips step 2. **Submit for approval** sends the request.

**A second person approves.** Linking a project, changing its login and changing its data are each approved by someone else with permission to approve connections, never the person who asked (unless your tenant has turned off **Require a second person**). The approver sees the project, the connection, where it goes, the login and where that login comes from, **every other connection and project that login already reaches**, and what runs may do; for each picked item its description and, for a query, the tables it reads. The approval panel also shows whether the project's login is read-only (**Login: read-only**, **can change data**, **could not be checked fully** or **not checked yet**) with a **Check this login** button; **Approve** stays off until the login is checked and read-only (see [Project connections](/help/project-connections#the-projects-login-must-be-read-only)). Approvers find the waiting requests on [Approvals](/help/approvals#project-links-tab) and on this tab (**Review**). Until a change is approved, runs keep using the current login and data.

If a new version of a connection changes its login, the approver is told how many project links use the current login and **will stop until re-linked**.

## Mailbox connections: sending email

A mailbox connection can also **send** email, not only read it. On the connection's **Settings** tab, tick **This connection can send email** and give:

- **Send as**: the From address of every message sent through the connection.
- **SMTP server**: a host name or address only.
- **Port and security**: **587, STARTTLS**; **465, TLS**; or **25, no security**, which is accepted only in a Development environment.

Sending works with an IMAP mailbox. There is no daily limit and no Microsoft 365 option. Turning sending on is a new revision, approved by a second person. The approver sees **Can send email as X through host:port**, that the sign-in comes from each linked project's own login, never from the workflow, and the warning that approving lets any workflow in a linked project send from this address. A project can send only when its link has **Send email** ticked (see [Project connections](/help/project-connections#sending-email)). See [Send an email from a workflow](/help/send-an-email).

Once the connection is approved with sending on, the sending block shows **Send a test email to me**. It sends one message from the **Send as** address to **your own address only** (the one on your account; you cannot type another recipient) and shows the result in plain words, for example *A test email was sent to your own address. Check your inbox.* If no runner answers, it says *No answer from the runner. Try again.* Before approval the block says to send a test email after the connection is approved. Save any change to the details first.

## Test connection

**Test connection** (the **Test** tab) checks that the platform can reach the service, or sends one read-only GET to a path you give. It sends a short test job and the page waits for the result. The test does not change anything. One result is shown in plain words:
- **OK**: the server answered.
- **Address not allowed**: cloud metadata, link-local and the platform's own addresses, and loopback outside Development, are always refused. Check the base URL.
- **Name not found**, **cannot connect**, **secure connection failed**, **timeout**: the network or the server is the problem.
- **Error status**: the server is reachable but answered with an error. For an **Active** revision a 401 or 403 means the server rejected the credential: check the credential scope and that the secret in the vault is current. A Draft is tested with its credential only **after it has been submitted for approval**, and only at its own server; an Active revision is tested with it at its approved server. Otherwise it is tested without it (a 401 or 403 is then expected) and the page says: **The credential orders-read was not sent: it goes only to the server of a connection a second person approved. Submit this revision for approval to test with the login, or, if it is already approved for a different server, get this revision approved first or test without the login.** See [Add a connection](/help/add-a-connection#testing-with-the-credential).
- **Redirect**: redirects are not followed; use the final address.
- **Browser connections** are tested by opening the start page once, with no login (the **Open start page** button on the connection's **Test** tab, or in the wizard). The result says how long it took and the status, or the reason and the fix (the page did not load, the address is refused by a fixed protection, the browsers are busy, or browsers are not turned on). A warning appears when the start page sent the browser to another site, because a login is typed only on the start site.
- **Expired**: no test runner finished in time. This is not a failure of your connection; try again.

A **cannot connect** result can also mean a credential problem on the test runner; an Admin can see the reason in the audit.

If a test is already open you are told so, and tests are rate limited; wait a moment.
