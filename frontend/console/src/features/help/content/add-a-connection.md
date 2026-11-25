# Add a connection

A **connection** is how the platform reaches a service it reads from: an API, a database or a file store. You add every kind the same way, with one wizard: **Build > Agent Hub > Connectors > Connections > + Add connection**. You need permission to manage connectors to start it. You never create a connector definition first: the wizard writes one for you behind the scenes from what you choose, and shows it only under the connection's **Advanced** tab, for developers.

A connection only **reads**. It can never change anything in the service it connects to. The one exception is a **mailbox**: an email intake marks each message it has handled (see [Mailbox (email)](#mailbox-email)).

## The five steps

1. **Type.** Pick what you are connecting to. The cards are grouped as **Databases**, **Files and storage** and **Services**. A type that is not enabled yet shows **Coming soon** and cannot be chosen. Once you have saved a draft the type is fixed; to use another type, start a new connection.
2. **Details.** A short form for that type: a name, the address, and a **credential picked by name**. The secret itself stays in the vault and is never typed or shown here. Leaving this step saves a **draft** of the connection, which the next steps need.
3. **Test.** The platform's test runner sends one read-only request (or checks that the address is reachable) and tells you in plain words what happened: the status, the time, and a short **redacted preview** of the answer. The preview shows the shape of the answer, never the values. Testing is optional and you can skip it. Tests are rate limited (10 per 10 minutes for you, 20 per hour for a connection); if you hit the limit, wait a while.
4. **Discover.** Choose what the connection can read, with tick boxes. See the section for your type below.
5. **Review.** A summary of what will be saved. **Save draft** keeps your work for later. **Submit for approval** sends it to a second person.

## One approval

One approval covers the connection **and** its generated definition. A second person with permission to publish connectors reviews exactly what you built: the operations (each with its method, marked added, removed or changed), the settings that changed, the credential and the host it will be sent to, and everyone who worked on it. They approve it, and that publishes the definition and makes the connection active in one step.

- You cannot approve your own submission, and neither can anyone who saved any part of it: **You cannot approve this connection because you submitted it or helped author it. Another person with publish rights must approve it.**
- If the draft is edited after it was submitted, the submission is marked **changed since it was submitted** and must be submitted again.
- You can **Withdraw submission** while it is pending (permission to manage connectors; the page asks you to confirm). The draft stays and you can submit it again.

## Continue a draft

A draft connection can be reopened where you left off. On its page, choose **Continue setup** (top right): the wizard opens at **Discover** with the name, credential and details you saved. A SQL Server draft also offers **Discover tables and views** on its **Readable items** tab, and **Cancel** takes you back to the connection. A SQL Server connection with no table or view chosen cannot be submitted, in the wizard or on its page: it says **Choose at least one table or view in Discover** and a button goes there.

## Tools come after approval

A tool can only use an approved connection. After the approval, open the connection's **Tools** tab and choose **Generate draft tools** for the items you want. Each becomes a draft tool you can review and publish in Agent Hub. Before approval the tab says so and offers nothing.

## The connection page

A connection has five tabs: **Details** (its settings, revisions and, for a submitted connection, the approval), **Readable items** (what it can read), **Tools**, **Test**, and **Advanced** (the generated definition's JSON, its versions, a comparison and an export). Connections created before the wizard keep working and stay reachable: their Advanced tab links to the definition screen, which is now under **Advanced: Definitions** beside the Connections list.

## Allowed hosts

A credential is only ever sent to a host that its credential scope allows. An **Admin** keeps the list under **Connectors > Allowed hosts** (the section is hidden for everyone else).

- A new host is **Pending** until a **different Admin** approves it: **A different Admin must approve this host: you added it yourself.**
- A host can be a name, a name with a port, or a wildcard such as `*.example.com` (one level only; the page shows a warning for it).
- **Remove** takes effect at once and asks you to confirm. Removing the last host does not turn the restriction off.
- A scope with no hosts shows **No allowed hosts set**: active connections still receive it on any permitted host until an Admin sets the list. Tests and sample requests are different: they never send the credential to a scope with no list, whether the connection is a draft or already approved.

## Testing with the credential

A test, or a sample request in Discover, is sent **with its real credential** only when the address is on the credential scope's allowed list. This holds for a draft and for an approved (active) connection alike. Otherwise it still runs, **without** the credential, and says so: **This host is not allowed for credential orders-read; ask an Admin to allow it.** If the scope has no list at all, the message adds: **No allowed hosts are set for this credential yet.** So a test request or sample request needs an allowed-hosts list to send the credential, even for an approved connection. A 401 or 403 in that case is expected, because nothing was sent. Ask an Admin to set the list, then test again. A test only ever reads (GET or HEAD), never follows a redirect, and never shows the secret or the full answer.

## REST API

Use this for any web API that answers JSON.

- **Details:** a name, the **Base URL** (for example `https://api.example.com/v1`), an optional credential and how it is sent (a bearer token, user name and password, or an API key in a header), an optional **Test request path** such as `/health`, and the records-per-call cap (1 to 1,000).
- **Discover** offers three ways:
  - **From a sample request**: paste the address of one call that works, under your base URL. Do not put keys or tokens in it. The test runner calls it once and proposes the method, the path (with ids turned into parameters) and the shape of the answer, as names and types only. Tick it, adjust the key and name if you like, and add it.
  - **Import a spec**: upload an OpenAPI 3 or Postman file (up to 2 MiB), or give a **link** to one. A file is checked by the platform and **nothing is saved** by choosing it: no definition is created until you save the connection and it is approved. A link is fetched by the test runner only, from hosts the platform allows, with no redirects and no credential; signed or credentialed links are refused, so upload the file instead. Every operation found is ticked; untick what you do not want. See [Import an API description](/help/import-connector).
  - **Add manually**: type a key, a name, GET or HEAD, and a path.

## SQL Server

The **SQL Server** card is available once your platform's test runner offers the SQL Server engine; until then it shows **Coming soon**. It reads tables and views through tools an owner approves. See [Connect a database](/help/connect-a-database) for what the engine allows.

**Before you start**
- Ask for a **read-only login** for the database and have an Admin store it in the vault. In the wizard you pick it **by name** under **Database login**; its user name and password are never typed or shown in the Console.
- The server must be on the platform's allowed server list, and on the **allowed hosts** of the login you pick (see below).

**Details**
- **Name** and **Description**. A connection only reads data; it can never write.
- **Server**, **Port** (1433 by default) and **Database**.
- **Encryption:** **Mandatory** (the default) or **Strict**. **Optional** is allowed in Development only.
- **Trust the server certificate** is for **Development only**: it skips certificate checks. Leave it off anywhere else.
- **Read intent** (on by default) asks for a read-only replica where the server offers one.
- **Query cost limit:** **Default** refuses queries the server estimates as very expensive. **Custom** lets you enter your own limit from 1 to 10,000 (the limit box appears only then). **Off** removes the limit. Custom and Off are part of what the approver sees, so a second person confirms them.
- **Database login:** the vault login, picked by name.

Leaving Details saves a **draft**. The draft cannot be submitted yet: it has no tables chosen.

**Allowed hosts for the server.** The login is sent only to a server on its allowed hosts list, which an Admin keeps under **Connectors > Allowed hosts** (add the server and port, and a different Admin approves it). A login with **no allowed hosts at all is never sent anywhere**, to a draft test or to a live connection: every use is refused until an Admin adds and approves a host. When you pick such a login in Details, the wizard warns you before you save. If the server is not listed, Test says so in words that match the case: *This server is not on the allowed hosts for login orders-sql; ask an Admin to allow it.* (the login has a list, the server is not on it), *No allowed hosts are set for login orders-sql, so it is never sent* (the login has no list yet), or, when the server is listed, that the cause is something else (the login itself or the vault; an Admin can see the reason in the audit). An Admin with the right sees a link to the Allowed hosts screen where it helps.

**Test.** The test runner connects once from the execution zone with the vault login and tells you in plain words what happened (the server could not be found, the login was refused, the database name does not match, and so on). It also checks the login's rights and **warns when it can do more than read**, for example: *This login can write data. Use a read-only login.* It can also warn that the login can change the database structure, run stored procedures, is a server administrator, or can reach other databases. Fix the login, then test again. Testing is optional; it is rate limited like other tests.

**Discover.** Choose **Discover tables and views**. The test runner lists the tables and views the login can read, with the number of columns of each. Tick the ones to offer, or use **Select all** and **Select none**. If the database is very large the list is cut and says so. At least one table or view must be ticked: submitting without one says **Choose at least one table or view in Discover before submitting.** If you change the server or database afterwards, the earlier list no longer applies and you discover again.

**One approval.** Submit sends the connection, its details (server, port, database, encryption and the cost limit) and the tables you ticked to a second person with publish rights. They see every detail, and a cost limit turned **Off** (or set to Custom) is highlighted as a notable change. Approving makes the connection active and publishes its generated definition in one step.

**After the wizard.** On the connection's **Details** tab you can change the server, database, encryption and cost limit of a **draft**; once a revision is submitted or approved its details are **frozen** and shown read-only. To change a **live** (Active) connection, choose **Edit (new draft)**: you can change the details **and the database login**, and **Save as new draft** starts the next draft revision. The live revision keeps running, unchanged, until a second person approves the draft; test the draft and submit it from the approval panel like a new connection. While a test or discovery is running, saving is refused with *Wait for the running test or discovery to finish, then save again.* **Tools:** once the connection is approved, the **Tools** tab lists its tables and views and **Generate draft tools** makes a draft tool for each one you tick, to review and publish in Agent Hub. **Readable items** lists the tables and views (schema and name, and what each does). The **Test** tab runs the same test as the wizard.

## Mailbox (email)

The **Mailbox (email)** card is available once your platform's test runner offers the mailbox engine; until then it shows **Coming soon**. A mailbox connection lets an **email intake** read one folder of an inbox and start a queue item or a workflow run from each message. See [Start a workflow from an email inbox](/help/start-a-workflow-from-an-email-inbox). Unlike the other types, an intake does more than read: after it stores a message it **marks it on the server** (a keyword, or a move to a folder) so the message is handled once.

- **Details:** a name, the **IMAP server**, the **port** (993 by default), the **security** (**implicit TLS** or **STARTTLS**; there is no plain option) and the **mailbox login**, picked by name (target type **Mailbox**). The user name and password stay in the vault and are never typed or shown. **Microsoft 365 is not available yet.**
- **Allowed hosts:** like any login, it is sent only to a server on its allowed hosts, which an Admin keeps under **Connectors > Allowed hosts**. A login with none is never sent anywhere.
- **Test:** signs in and opens the inbox without reading a message, and says whether the server accepts custom keywords and MOVE.
- **Discover:** **List folders** shows the folder names (at most 200). Nothing is ticked here; you choose the folder when you create an intake.
- **Review and approval:** a second person must approve the connection, as for every type. After that, its **Email intake** tab creates and runs intakes. A mailbox has no tools, so it has no Readable items or Tools tab.

## Other types

PostgreSQL, Oracle, MongoDB, Amazon S3, Azure Blob, Upload file and MCP server appear as **Coming soon**. Each will plug into this same wizard when its engine arrives, with its own short form and its own Discover step.

## Troubleshooting

- **The name is taken:** connection names are unique in your tenant. Pick another.
- **This definition belongs to a connection:** the definition screens (Advanced: Definitions) cannot save into, or import into, a definition the wizard generated. Change it in that connection's wizard, or read it on the connection's **Advanced** tab.
- **Host not allowed:** ask an Admin to add the host under Allowed hosts, or check the base URL.
- **Redirect:** redirects are never followed. Use the final address.
- **Too many tests:** wait a while and try again.
- **SQL Server: the login was not handed to the test runner:** read the sentence: either the server is not on the allowed hosts of the login you picked, or the login has no allowed hosts at all (it is then never sent). Ask an Admin to add and approve the server under Allowed hosts.
- **SQL Server: Wait for the running test or discovery to finish, then save again:** a test or discovery is still open on the connection. Wait for it, then save.
- **SQL Server: cannot submit:** tick at least one table or view in Discover.
