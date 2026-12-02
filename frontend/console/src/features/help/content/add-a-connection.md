# Add a connection

A **connection** is how the platform reaches a service it reads from: an API, a database, a mailbox or a website. You add every kind the same way, with one wizard: **Configure > Connections > + Add connection**. You need permission to manage connectors to start it. You never create a connector definition first: the wizard writes one for you behind the scenes from what you choose, and shows it only under the connection's **Advanced** tab, for developers.

A connection only **reads**. It can never change anything in the service it connects to. The one exception is a **mailbox**: an email intake marks each message it has handled (see [Mailbox (email)](#mailbox-email)).

## The five steps

A REST API has five steps. **SQL Server** and **Mailbox** add a **Sign-in** step after Details (six steps). **Browser** adds Sign-in too but has no Discover step: Type, Details, Sign-in, Test and Review (five steps).

1. **Type.** Pick what you are connecting to. The cards are grouped as **Databases**, **Files and storage** and **Services**. A type that is not enabled yet shows **Coming soon** and cannot be chosen. Once you have saved a draft the type is fixed; to use another type, start a new connection.
2. **Details.** A short form for that type: a name, the address, and, for a REST API, a **credential picked by name**. The secret itself stays in the vault and is never typed or shown here. For Browser, SQL Server and Mailbox the login is chosen in the next step, **Sign-in**. Leaving the last of these steps saves a **draft** of the connection, which the Test step needs.
3. **Sign-in** (Browser, SQL Server and Mailbox only). See [Sign-in: logins by name](#sign-in-logins-by-name).
4. **Test.** The platform's test runner sends one read-only request (or checks that the address is reachable) and tells you in plain words what happened: the status, the time, and a short **redacted preview** of the answer. The preview shows the shape of the answer, never the values. If you picked a credential, **Run test** first submits the draft for you, in the same click: see [Testing with the credential](#testing-with-the-credential). Testing is optional and you can skip it. Tests are rate limited (10 per 10 minutes for you, 20 per hour for a connection); if you hit the limit, wait a while.
5. **Discover.** Choose what the connection can read, with tick boxes. See the section for your type below. Browser has no Discover step.
6. **Review.** A summary of what will be saved. **Save draft** keeps your work for later. **Submit for approval** sends it to a second person. Review also offers an optional **Link to a project** (see [Link a project at the same time](#link-a-project-at-the-same-time)).

## Sign-in: logins by name

A login is a user name and password (or, for Microsoft 365, an app registration) kept in the platform's **vault**. **The platform never takes a password.** The Console has no box for a user name or a password: your **vault team** stores the login in the vault, and the platform reads it from there only at the moment a run needs it. You pick a login **by name**. You never type a scope name or a target type: the platform works those out. The step has up to three choices:

- **Use a saved login.** Pick one from the list. Each shows **used by N connections**, so you can see what else uses it, and the chosen login shows its **vault status** (see below). To change a login, change it in the vault: the platform reads it from there at run time. There is no Replace login.
- **New login.** Fill in **Name** (it starts as the connection name followed by the word login), **Kind** (only the kind this connection accepts: **Username and password** for SQL Server, Browser and an IMAP mailbox, **Microsoft 365 app** for a Microsoft 365 mailbox) and **Belongs to** (**Shared** here, because the connection does not exist yet), then choose **Create login**. Nothing is written to the vault. The page then says **Store this login in your vault at** a vault entry name, with a **Copy** button, and lists the **fields** to store (for example *fields: username, password*). Give both to your vault team. The new login is chosen for you.
- **No sign-in** (Browser only). Use it when the start page is public.

SQL Server and Mailbox need a login, so they have no **No sign-in** choice.

- **The vault status.** Next to a login you see **In the vault**, **Not in the vault yet**, **Not checked yet** or **Could not check**. Choose **Check the vault now** to ask again; the answer comes back in a few seconds (**Checking...** meanwhile). The check only asks whether the entry exists; it never reads the login. You can wait: a connection can be approved before the login is stored.
- **A run fails until the login is stored.** If a run (or a test) reaches a login that is not in the vault, the step fails with *The login [login name] is not in the vault yet. Ask your vault team to store it at [entry name].* Store it, then run again. A mailbox intake in that state pauses and says *The mailbox login is not in the vault yet. Ask your vault team to store it, then start the intake again.*
- **For local development,** you play the vault team: run `scripts\dev-add-vault-login.ps1` with the entry name shown here. It asks for the user name and the password without showing them. See `docs/local-development.md`.
- **New login is greyed out** when you lack permission to manage connections and assets. The step says so.
- **Advanced** (closed by default) shows the credential target type and scope name the platform chose, read only.
- Creating a login approves nothing. The login is sent only to the site of the connection a second person approves.

## One approval

One approval covers the connection **and** its generated definition. A second person with permission to publish connectors reviews exactly what you built: the operations (each with its method, marked added, removed or changed), the settings that changed, the credential and the host it will be sent to, and everyone who worked on it. They approve it, and that publishes the definition and makes the connection active in one step.

- You cannot approve a connection you prepared or submitted yourself, unless your tenant has turned off **Require a second person** (see [Personas](/help/personas#approval-rule)): **You prepared or submitted this connection, so someone else must approve it.** Someone who only helped save part of the draft is not blocked; the **Who worked on this** list is for information.
- When your tenant does not require a second person, you see **Approve** enabled with the note **A second person is not required in this tenant, so you can approve this yourself**. The approval is recorded as self-approved, and afterwards the page says **Approved by you (a second person is not required in this tenant)**.
- If the draft is edited after it was submitted, the submission is marked **changed since it was submitted** and must be submitted again.
- **Who approves:** any one person who holds the permission to publish connectors and is not the one who prepared or submitted it. The Approver persona has it. If **Approve** is unavailable, the panel says why next to the button and lists **Who can approve** by name (or says that nobody can yet).
- Submitting again after Discover replaces your own submission that is still waiting; you do not need to withdraw it first. If someone else's submission is already waiting, the page tells you who submitted it.
- You can **Withdraw submission** while it is pending if you submitted it, or if you are a tenant Admin (the page asks you to confirm). The draft stays and you can submit it again.

## Link a project at the same time

On **Review**, tick **Link this connection to a project when I submit it** to ask for the connection's first project link in the same step. Choose the **Project** (you must be an admin of it), **How this project signs in** (a saved login of the kind the connection accepts; a connection that uses no login skips this) and **Data it can read** (everything, or only the items you tick). **Submit for approval** stays unavailable until these are finished or you untick the box.

- The approver sees a **Project link** block (project, login, data) beside the connection. **One Approve** makes the connection active and approves the link; withdrawing the submission withdraws the link too.
- If it is refused you are told why in plain words and stay on Review: only a project admin can link, the project was not found, a login is needed, the login is the wrong kind, nothing was ticked, an item is not part of the connection, too many link requests, or a link for that project is already waiting.
- A new login cannot be added here. Add it from the connection's **Projects** tab later, or choose an existing login. You can always link more projects from the **Projects** tab ([Project connections](/help/project-connections)).

## Continue a draft

A draft connection can be reopened where you left off. On its page, choose **Continue setup** (top right): the wizard opens at **Discover** (at **Review** for a Browser connection, which has no Discover) with the name, login and details you saved. A SQL Server draft also offers **+ Add tables or views** on its **Data** tab, and **Cancel** takes you back to the connection. A SQL Server connection with no table or view chosen cannot be **approved**: it says **Choose at least one table or view in Discover** and a button goes there. Clicking **Run test** or a Discover button submits it early for you, which lets you test and discover with the login; the approver sees it as **Waiting for Discover** with **Approve** unavailable, until you choose tables and submit again.

## Tools come after approval

A tool can only use an approved connection. After the approval, open the connection's **Tools** tab and choose **Generate draft tools** for the items you want. Each becomes a draft tool you can review and publish in Agent Hub. Before approval the tab says so and offers nothing.

## The connection page

A connection has five tabs: **Details** (its settings, revisions and, for a submitted connection, the approval), **Readable items** (what it can read), **Tools**, **Test**, and **Advanced** (the generated definition's JSON, its versions, a comparison and an export). Connections created before the wizard keep working and stay reachable: their Advanced tab links to the definition screen, which is now under **Configure > Connections > Advanced > Definitions**.

## Where a credential goes

There is no list of allowed hosts to keep. The rule is simple: **a credential is sent only to the server of a connection that a second person approved, and only to that server.** The server is the one written in the connection (its base URL, its database server and port, or its mail server), never one typed into a test request.

- Changing a connection's server makes a **new revision** that needs approval again. A credential shared by several connections goes to each connection's own approved server only.
- A few addresses are **always refused**, with no setting that changes it: cloud metadata and link-local addresses, the platform's own servers, and loopback (`localhost`) outside a Development install. Private and company-internal addresses are fine: reaching them is the job of your network's own rules.
- Nothing about the secret changes: it stays in the vault, is never typed or shown here, and every use is recorded in the audit.
- When the credential is already approved for exactly this server, the approver's page says **Server already approved for** that credential, and a test of an unsubmitted draft there is allowed and audited as such (policy `ApprovedDestination`, revision state Draft, submitted false); this is information only, and a second person must still approve every new connection.

## Testing with the credential

A test, or a sample request in Discover, is sent **with its real credential** only after the draft has been **submitted for approval**, and only to the draft's own server. **The exception:** when a second person has already approved this credential for exactly this server and port, a draft at that same server can test and discover with it straight away, with no early submission; any other server still needs the submission. That is why, once you picked a credential, **Run test** (and the Discover buttons) first record that submission for you, in the same click. The draft is marked **still setting up**: approvers cannot approve it until you submit from **Review**, which stays the real submit.

- If the draft was **not submitted**, or the credential is **already approved for a different server**, the test still runs but **without** the credential, and says so: *The credential orders-read was not sent: it goes only to the server of a connection a second person approved. Submit this revision for approval to test with the login, or, if it is already approved for a different server, get this revision approved first or test without the login.* A 401 or 403 in that case is expected, because nothing was sent.
- A test only ever reads (GET or HEAD), never follows a redirect, and never shows the secret or the full answer.

## REST API

Use this for any web API that answers JSON.

- **Details:** a name, the **Base URL** (for example `https://api.example.com/v1`), an optional credential and how it is sent (a bearer token, user name and password, or an API key in a header), an optional **Test request path** such as `/health`, and the records-per-call cap (1 to 1,000).
- **Discover** offers three ways:
  - **From a sample request**: paste the address of one call that works, under your base URL. Do not put keys or tokens in it. The test runner calls it once and proposes the method, the path (with ids turned into parameters) and the shape of the answer, as names and types only. Tick it, adjust the key and name if you like, and add it.
  - **Import a spec**: upload an OpenAPI 3 or Postman file (up to 2 MiB), or give a **link** to one. A file is checked by the platform and **nothing is saved** by choosing it: no definition is created until you save the connection and it is approved. A link is fetched by the test runner only, with no redirects and no credential (cloud metadata, link-local and the platform's own addresses are refused); signed or credentialed links are refused, so upload the file instead. Every operation found is ticked; untick what you do not want. See [Import an API description](/help/import-connector).
  - **Add manually**: type a key, a name, GET or HEAD, and a path.

## SQL Server

The **SQL Server** card is available once your platform's test runner offers the SQL Server engine; until then it shows **Coming soon**. It reads tables and views through tools an owner approves. See [Connect a database](/help/connect-a-database) for what the engine allows.

**Before you start**
- Ask for a **read-only login** for the database. In the wizard you pick it **by name** in the **Sign-in** step, or create it there (**New login**); its user name and password are never typed or shown in the Console: your vault team stores them.
- There is no server list to ask for: the login goes only to the server you enter here, once a second person approves the connection (see [Where a credential goes](#where-a-credential-goes)).

**Details**
- **Name** and **Description**. A connection only reads data; it can never write.
- **Server**, **Port** (1433 by default) and **Database**.
- **Encryption:** **Mandatory** (the default) or **Strict**. **Optional** is allowed in Development only.
- **Trust the server certificate** is for **Development only**: it skips certificate checks. Leave it off anywhere else.
- **Read intent** (on by default) asks for a read-only replica where the server offers one.
- **Query cost limit:** **Default** refuses queries the server estimates as very expensive. **Custom** lets you enter your own limit from 1 to 10,000 (the limit box appears only then). **Off** removes the limit. Custom and Off are part of what the approver sees, so a second person confirms them.
- The login is chosen in the **Sign-in** step, not here.

Leaving Details saves a **draft**. The draft cannot be **approved** yet: it has no tables chosen. To try the login first, just use **Run test** on the Test step (below).

**Run test submits the draft.** The login is sent only to the server of a submitted revision. So with a login picked, **Run test** (and **Discover tables and views**) first submits the draft early, with no tables chosen yet, then runs with the vault login against that server, all in one click. A short line above the button says so, naming the login. The approver sees the draft as **Waiting for Discover** until you choose tables and submit from **Review**. If that early submit fails, its error is shown and no test runs. On a developer machine, for example a database at `localhost\SRI` port 1433, Details, Sign-in, **Run test**, then **Next** to Discover works with no other setup (loopback is allowed in Development only). If a test says the login was not sent, read the sentence: the draft is not submitted yet, or the login is already approved for a different server (submit for approval, or use a login approved for this server), or, when the login is approved for this server, the cause is something else (the login itself or the vault; an Admin can see the reason in the audit).

**Test.** The test runner connects once from the execution zone with the vault login and tells you in plain words what happened (the server could not be found, the login was refused, the database name does not match, and so on). It also checks the login's rights and **warns when it can do more than read**, for example: *This login can write data. Use a read-only login.* It can also warn that the login can change the database structure, run stored procedures, is a server administrator, or can reach other databases. Fix the login, then test again. Testing is optional; it is rate limited like other tests.

**Discover.** Choose **Discover tables and views**. The test runner lists the tables and views the login can read, with the number of columns of each. Tick the ones to offer, or use **Select all** and **Select none**. If the database is very large the list is cut and says so. At least one table or view must be ticked before the connection can be approved. A draft submitted early shows **Waiting for Discover** to the approver, with **Approve** unavailable. When you tick tables and submit again from **Review**, the earlier submission is replaced and the approver can approve. If you change the server or database afterwards, the earlier list no longer applies and you discover again.

**One approval.** The final **Submit for approval** (on Review) sends the connection, its details (server, port, database, encryption and the cost limit) and the tables you ticked to a second person with publish rights. They see every detail, and a cost limit turned **Off** (or set to Custom) is highlighted as a notable change. Approving makes the connection active and publishes its generated definition in one step.

**After the wizard.** On the connection's **Settings** tab you can change the server, database, encryption and cost limit of a **draft**; once a revision is submitted or approved its details are **frozen** and shown read-only. To change a **live** (Active) connection, choose **Edit (new draft)**: you can change the details **and the database login**, and **Save as new draft** starts the next draft revision. The live revision keeps running, unchanged, until a second person approves the draft; test the draft and submit it from the approval panel like a new connection. While a test or discovery is running, saving is refused with *Wait for the running test or discovery to finish, then save again.* **Tools:** once the connection is approved, the **Tools** tab lists its tables and views and **Generate draft tools** makes a draft tool for each one you tick, to review and publish in Agent Hub. **Data** (it replaces Readable items on a SQL Server connection) lists the tables, views and queries with their kind and status: use **+ Add tables or views** to discover more, and **+ Write a query** to add a read-only query with named inputs; both go to the draft and are approved together with the connection. A query can be test-run only once the connection has been approved, with its approved login. See [Connections](/help/connections#data-tables-views-and-queries-sql-server). The **Test** tab runs the same test as the wizard.

## Mailbox (email)

The **Mailbox (email)** card is available once your platform's test runner offers the mailbox engine; until then it shows **Coming soon**. A mailbox connection lets an **email intake** read one folder of an inbox and start a queue item or a workflow run from each message. See [Start a workflow from an email inbox](/help/start-a-workflow-from-an-email-inbox). Unlike the other types, an intake does more than read: after it stores a message it **marks it on the server** (a keyword, or a move to a folder) so the message is handled once.

- **Details:** a name, the **IMAP server**, the **port** (993 by default), the **security** (**implicit TLS** or **STARTTLS**; there is no plain option) and, in the **Sign-in** step, the **mailbox login**, picked by name. The user name and password stay in the vault, stored by your vault team, and are never typed or shown. **Microsoft 365 is not available yet.**
- **Where the login goes:** like any login, it is sent only to the mail server of an approved revision. On the Test step, **Run test** submits the draft first and then signs in with the vault login.
- **Test:** signs in and opens the inbox without reading a message, and says whether the server accepts custom keywords and MOVE.
- **Discover:** **List folders** shows the folder names (at most 200). Nothing is ticked here; you choose the folder when you create an intake.
- **Review and approval:** a second person must approve the connection, as for every type. After that, its **Email intake** tab creates and runs intakes. A mailbox has no tools, so it has no Readable items or Tools tab.

## Browser (website)

The **Browser (website)** card, under **Services**, lets agents use a website through a browser the platform runs on its Runner. It is available once the platform team has switched the browser engine on; until then it shows **Coming soon**. See [Browser automation](/help/browser-automation).

- **Details:** a **Name**, a **Description**, the **Start URL** (the page the browser opens first; it cannot have a `?` query string), **Browser per** (**One per run** or **One per step**), the **Evidence** to keep (**Screenshot when a step fails**, which is on by default, **Screenshot after every step**, **Record a trace**) and **Accept downloads**.
- **Sign-in:** a saved login, a new login, or **No sign-in**. The login is typed only on the start site.
- **Test:** **Open start page** opens the start page once in a fresh browser, with **no login**, and tells you in words what happened: how long it took and the status, or the reason and what to do. Nothing is stored from the page. If the start page sent the browser to another site, a warning says *A login is typed only on the start site*. The platform always refuses some addresses (cloud metadata, link-local, the platform's own servers, and this machine's own address outside Development).
- **No Discover, no tools.** Agents use the connection through the **Web Navigator** template and the browser actions. Review says so.
- **Approval:** a second person with publish rights approves the connection and sees the start page, how the browser is shared, the evidence and downloads, and the login with the site it goes to.

## Other types

PostgreSQL, Oracle, MongoDB, Amazon S3, Azure Blob, Upload file and MCP server appear as **Coming soon**. Each will plug into this same wizard when its engine arrives, with its own short form and its own Discover step.

## After approval: link the projects that will use it

An approved connection is usable by **no project** until a project is linked to it. After a second person approves the connection, open its **Projects** tab and choose **+ Link a project** (or open the project's **Connections** tab and choose **+ Use a connection**). For each project you pick the login it signs in with (an existing Credential asset, or a new login that becomes a Credential asset in that project) and the data it may read, and a second person approves the link. The login you set up in the wizard's Sign-in step is offered first, as **this connection's own login**, but each project can use a different one. Connections that were in use before project links existed were linked for you automatically, marked **carried over**. See [Project connections](/help/project-connections).

## Troubleshooting

- **The name is taken:** connection names are unique in your tenant. Pick another.
- **This definition belongs to a connection:** the definition screens (Configure > Connections > Advanced > Definitions) cannot save into, or import into, a definition the wizard generated. Change it in that connection's wizard, or read it on the connection's **Advanced** tab.
- **This address isn't allowed:** cloud metadata, link-local and the platform's own addresses, and loopback outside Development, are always refused. Check the base URL or server.
- **Redirect:** redirects are never followed. Use the final address.
- **Too many tests:** wait a while and try again.
- **SQL Server: the login was not handed to the test runner:** read the sentence: either this draft is not submitted yet (**Run test** in the wizard submits it for you), or the login is already approved for a different server (use a login approved for this server).
- **SQL Server: Wait for the running test or discovery to finish, then save again:** a test or discovery is still open on the connection. Wait for it, then save.
- **SQL Server: cannot approve (Waiting for Discover):** tick at least one table or view in Discover, then submit again from Review.
