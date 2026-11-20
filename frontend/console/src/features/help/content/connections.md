# Connections

A **connection** binds a [connector definition](/help/connectors) to a real service: a base URL, the definition's parameters and the **name** of a credential. You find connections in **Build > Agent Hub > Connectors > Connections**.

**To add a new connection, use [+ Add connection](/help/add-a-connection)**, the wizard for every type. It creates the definition for you and needs only one approval. The list shows each connection's name, type, target, status and tools.

## Create from an existing definition (older flow)

Connections that use a shared, already published definition can still be created with **New connection from a definition**, and connections made that way keep working. It asks for:
- the **definition** (only published definitions are offered),
- the **base URL**,
- the **parameters** the definition asks for (required ones are marked),
- the **credential target type** and **credential scope name**: names of a credential held by the Credential Broker. The secret lives in the vault, never here, and scope names are bound to your tenant (letters, digits and inner hyphens, 1 to 40 characters). Fill in both or neither,
- **Max records per call**, from 1 to 1,000. See [Results and artifacts](/help/connector-results).

## Revisions

A connection keeps numbered **revisions**. Exactly one can be **Active**: that revision is the one tools use, and it is marked in the list. A new revision starts as a draft.

- **Save draft** stores your changes as a draft revision.
- **Activate** makes the draft the Active revision. The author of a revision cannot activate it: **Another person with publish rights must activate this revision.** A connection made with the wizard is not activated this way: it is **submitted for approval** and approved once, together with its generated definition (see [Add a connection](/help/add-a-connection)).
- **Discard draft** removes the draft after you confirm.
- **Archive connection** asks you to confirm. Tools that use an archived connection stop running.

If a connection has no Active revision, the page says so, and no tool can run against it.

**Changing a live SQL Server connection.** On the **Details** tab, **Edit (new draft)** lets you change the details and the database login of an Active SQL Server connection. Saving creates the **next draft revision**; the Active revision is untouched and keeps serving tools. The draft is tested and submitted for approval like a new connection, and it replaces the live revision only when a second person approves it. A database login with **no allowed hosts is never sent** to any server, so a connection using it cannot run until an Admin adds and approves a host (see [Add a connection](/help/add-a-connection)). Once the connection is approved, the **Tools** tab can **Generate draft tools** for its tables and views.

## Test connection

**Test connection** (the **Test** tab) checks that the platform can reach the service, or sends one read-only GET to a path you give. It sends a short test job and the page waits for the result. The test does not change anything. One result is shown in plain words:
- **OK**: the server answered.
- **Host not allowed** or **private address**: the platform refuses that host. Check the base URL.
- **Name not found**, **cannot connect**, **secure connection failed**, **timeout**: the network or the server is the problem.
- **Error status**: the server is reachable but answered with an error. For an **Active** revision a 401 or 403 means the server rejected the credential: check the credential scope and that the secret in the vault is current. Any revision, Draft or Active, is tested with its credential only when the host is on the credential scope's **allowed hosts**; otherwise it is tested without it (a 401 or 403 is then expected) and the page says: **This host is not allowed for credential orders-read; ask an Admin to allow it.** If the scope has no list, it adds **No allowed hosts are set for this credential yet.**
- **Redirect**: redirects are not followed; use the final address.
- **Expired**: no test runner finished in time. This is not a failure of your connection; try again.

A **cannot connect** result can also mean a credential problem on the test runner; an Admin can see the reason in the audit.

If a test is already open you are told so, and tests are rate limited; wait a moment.
