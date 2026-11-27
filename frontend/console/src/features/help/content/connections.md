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

An open connection is a page of its own. A **breadcrumb** (*Agent Hub / Connectors / Connections / the connection's name*) takes you back. One white header holds the name, a **status chip** (*Active · v1*, *Draft v2 · waiting for approval*, *Not active yet*, *Archived*), a one-line summary and the actions at the right. The sections are one flat row of underline tabs hanging off the header, like a project page: **Settings**, **Readable items**, **Tools**, **Projects (N)**, **Approval**, **Test**, **History** and **Advanced** (a mailbox connection has **Settings**, **Email intake**, **Projects**, **Approval**, **Test**, **History** and **Advanced**). **Projects** shows only to people who can manage or approve connections, once the connection is approved; **Approval** shows for a connection made with the wizard. **Settings** holds the name and description (**Save name**) and **Where it connects** (the details, with **Save as next version**). **Readable items** lists what the connection can read. **Approval** shows what an approver decides on; the settings before and after, and the whole generated definition, are closed until you open them. **History** lists the versions. An older link that opens `details` goes to **Settings**. A **Details** card beside the tabs shows the status, since when it has been active, which tools and projects use it, the type, the connection ID (it never changes) and when it was created. A button that is not available says why when you hover it:

- **Save draft** stores your changes as a draft version.
- **Activate version N** makes the draft the Active version. The author of a version cannot activate it: **Another person with publish rights must activate this revision.** A connection made with the wizard is not activated this way: it is **submitted for approval** and approved once, together with its generated definition (see [Add a connection](/help/add-a-connection)).
- **Discard draft** removes the draft after you confirm.
- **Continue setup** reopens a wizard-made draft in the wizard at **Discover** (at **Review** for a Browser connection); **Withdraw submission** (in the approval panel) takes a pending submission back to a draft. You do not need to withdraw before submitting again: submitting again after Discover replaces your own waiting submission. See [Add a connection](/help/add-a-connection).
- **Archive connection** asks you to confirm. Tools that use an archived connection stop running.

If a connection has no Active version, the status line says *Not active yet*, and no tool can run against it.

**Changing a live SQL Server connection.** On the **Settings** tab, **Edit (new draft)** lets you change the details and the database login of an Active SQL Server connection. Saving creates the **next draft revision**; the Active revision is untouched and keeps serving tools. The draft is tested and submitted for approval like a new connection, and it replaces the live revision only when a second person approves it. A login goes only to the server of a revision a second person approved, so a changed server or login needs approval again before the live revision changes (see [Where a credential goes](/help/add-a-connection#where-a-credential-goes)). Once the connection is approved, the **Tools** tab can **Generate draft tools** for its tables and views.

## Projects: which projects can use a connection

A connection is the **destination**: one server and database, one site or one mailbox, approved once. Since project links, a project can use a connection only when it has an **approved link** to it. Each link names the project's own **login** (a Credential asset, shared or the project's own) and the **data** that project may read. Workflows and agents still name only the connection; the platform chooses the login from the project the run is in. See [Project connections](/help/project-connections) for how a run picks the login and what to do when a project is not linked.

The **Projects (N)** tab (shown to people who can manage or approve connections, once the connection is approved) lists every project linked to this connection:

- **Project**, with **Workflows outside a project** as a row like any other (only a tenant administrator can request that one). A link that existed before project links were introduced shows **carried over**: it was created for you from current use, so nothing stopped working, and you can review or remove it here.
- **Signs in with**: the login by name, **project asset** or **shared asset**, and what data the link allows (**Everything the connection offers** or **Only N picked items**). Nobody sees a user name or password.
- **Status**: **Approved**, **Waiting for approval** (a new link) or **Change waiting for approval** (the approved login and data stay in force until the change is approved).
- **Actions**, each shown only when you may do it: **Change login**, **Change data**, **Review** (for an approver), **Withdraw** (takes your waiting request back, after you confirm) and **Remove** (after you confirm: the project can no longer use the connection, and runs that start afterwards fail at the step; the login itself is not deleted).

**+ Link a project** opens a two-step form. Step 1 picks the project (projects not yet linked) and how it signs in: **Use a Credential asset** (only logins of a kind that fits this connection are offered) or **New login** (a **Name**, the **Kind** this connection accepts and **Belongs to** this project or Shared; it becomes a Credential asset, and the form then shows where your vault team stores it, with **Copy** and the fields; no user name or password is typed in the Console). Step 2, **Data it can read**, is **Everything this connection offers** or **Only what I pick**; something added to the connection later is **not** given to a project that picked items. A connection with no separate data to pick (a browser or mailbox) skips step 2. **Submit for approval** sends the request.

**A second person approves.** Linking a project, changing its login and changing its data are each approved by someone else with permission to approve connections, never the person who asked. The approver sees the project, the connection, where it goes, the login and where that login comes from, **every other connection and project that login already reaches**, and what runs may do. Approvers find the waiting requests on [Approvals](/help/approvals#project-links-tab) and on this tab (**Review**). Until a change is approved, runs keep using the current login and data.

If a new version of a connection changes its login, the approver is told how many project links use the current login and **will stop until re-linked**.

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
