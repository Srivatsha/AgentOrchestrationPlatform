# Add a connection

A **connection** is how the platform reaches a service it reads from: an API, a database or a file store. You add every kind the same way, with one wizard: **Build > Agent Hub > Connectors > Connections > + Add connection**. You need permission to manage connectors to start it. You never create a connector definition first: the wizard writes one for you behind the scenes from what you choose, and shows it only under the connection's **Advanced** tab, for developers.

A connection only **reads**. It can never change anything in the service it connects to.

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
- You can **Withdraw** a pending submission; it stays a draft.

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

Available when the SQL Server engine is enabled for your platform; until then its card shows **Coming soon**. When it is enabled the same wizard asks for the server, port, database and encryption mode, signs in with a read-only login held in the vault, and lists the tables and views it can read. See [Connect a database](/help/connect-a-database) for what the engine allows.

## Other types

PostgreSQL, Oracle, MongoDB, Amazon S3, Azure Blob, Upload file and MCP server appear as **Coming soon**. Each will plug into this same wizard when its engine arrives, with its own short form and its own Discover step.

## Troubleshooting

- **The name is taken:** connection names are unique in your tenant. Pick another.
- **This definition belongs to a connection:** the definition screens (Advanced: Definitions) cannot save into, or import into, a definition the wizard generated. Change it in that connection's wizard, or read it on the connection's **Advanced** tab.
- **Host not allowed:** ask an Admin to add the host under Allowed hosts, or check the base URL.
- **Redirect:** redirects are never followed. Use the final address.
- **Too many tests:** wait a while and try again.
