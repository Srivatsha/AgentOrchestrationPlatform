# Agent Hub

The **Agent Hub** (Build > Agent Hub) is where the building blocks of your workflows live: **agents**, the **tools** they may call, the **connectors** tools use, and the **node types** Workflow Studio offers. Agents and tools are reusable: you define one once, publish a version, and any number of workflows can use it.

You need permission to view agents to open the page. What you can change depends on your persona. Anything you cannot do is hidden, and the server checks every action again. See [Personas](/help/personas).

The page has five tabs, kept in the address so you can link to one:
- **Agents**: the agents in your tenant. You can create, edit, publish and archive them.
- **Templates**: ready-made starter agents the platform ships. You copy one into your tenant as a Draft, then publish it. See [Start from a template](/help/start-from-a-template), and the pages for the [Document Extractor](/help/template-document-extractor), [Validator](/help/template-validator), [Classifier / Router](/help/template-classifier-router) and [Summarizer / Reporter](/help/template-summarizer-reporter). Data Fetcher and Web Navigator are Planned until their engines exist. The browser engine is built, but the Web Navigator template waits for the next set of starter agents.
- **Tools**: the tools agents can call. You can create, edit and publish them; only Admins can archive them.
- **Connectors**: **Connections** (with **+ Add connection**, the wizard for every kind of connection: see [Add a connection](/help/add-a-connection) and [Connections](/help/connections)), the **Built-in catalog** (the connectors the platform knows and their operations; see [Connectors and operations](#connectors-and-operations); read only) and, for Admins, **Allowed hosts** (the hosts each credential may be sent to). Developers and older connections can reach **Advanced: Definitions**: see [Connector definitions](/help/connectors), [Import an API description](/help/import-connector) and [Results and artifacts](/help/connector-results).
- **Node types**: the steps Workflow Studio can place on a canvas, with their properties, outputs and limits. See [Node types](#node-types). Nothing here can be edited.

Use the project selector at the top right to show one project's agents and tools, or **All projects**.

## Reading the lists

Each row of the Agents and Tools tables shows:
- **Name** and, below it, the description. Select the name to open the item.
- **Project**: the project that owns it, or **Tenant-wide** when it belongs to no project. If it belongs to a project you are not a member of, the project's name is hidden and the column says **A project you are not in**.
- **Owner** (agents only): who created the agent. Tools do not record an owner, so that column is not shown for them.
- **Latest version**: for example `v3`, or `v3 (v4 draft)` when a newer draft is being worked on, or `Draft v1` when nothing is published yet.
- **Status**: **Draft** (nothing published yet), **Published**, or **Archived**.
- **Where used**: opens a list of where it is used. For an agent, that is the workflow versions that pin it. For a tool, it is the agent versions that have it on their allow-list.

If your project access is limited, workflows in projects you cannot reach are not listed, so the list may be shorter than the whole picture.

## Create an agent

1. Open the **Agents** tab and select **New agent**.
2. Enter a name and a description, and choose the project (or Tenant-wide). Select **Create agent**.
3. The editor opens. Fill in the **Instructions**, choose the tools, set the limits, and select **Save draft**.

## Edit an agent

The editor works on the **working copy**: the draft if there is one, or a copy of the latest version if everything is published. Saving a copy starts the next version as a new draft.

- **Instructions**: what the agent is told to do.
- **Model alias**: a name such as `standard` that [Models](/help/models) turns into a real model. Leave it empty for the default.
- **Max iterations** and **Max context tokens**: how long the agent may keep reasoning, and how much text it may hold.
- **Tool-call limits**: the most tool calls the agent may make in one model response, and in one run step. A call the platform refuses, or one that is malformed or names an unknown tool, still counts toward these limits. A tenant maximum can lower them further; Admins see that maximum next to the fields.
- **Tools this agent may call**: pick from tools that have a Published version and are not archived. Each tool is pinned at the version shown.
- **Contract (optional)**: an **Input schema** and an **Output schema**, each as a simple field list (**Form**) or as **JSON**. With them a workflow passes the agent named, typed fields and reads typed fields back. The output schema is handed in through a built-in `submit_result` tool, which **counts toward the tool-call limits**, so leave room for it. **Load example** fills in a Document Extractor or Validator starting point. Schemas are checked for JSON syntax as you type, and when you save the server lists any problem with its path under the schema it belongs to. Schemas are frozen when the version is published. See [Agent contracts](/help/agent-contracts).

## Publish a version

1. Save the draft. You publish exactly what was saved, so **Publish** is available only when there are no unsaved changes.
2. Select **Publish version N** and confirm.

After publishing, a **Published, with a warning** notice can appear. It means the version is published, and it says: *This agent can read connector data and also change data with another tool. Check that its instructions cannot be used to copy data out.* Read the instructions once more to be sure nobody could use the agent to copy data read from a connection into the system its other tool changes. The warning does not block anything and needs no action to dismiss.

A published version can never be changed. To change an agent, save a new draft. Publishing a new version does not move any workflow: workflows pin an exact version.

If the page says the version **changed since you looked**, someone else saved or published in the meantime and nothing was published. Select **Reload**, look at what is there now, and publish again.

If the page says **a different person must publish it**, the agent has a tool that writes or uses a credential scope, and the author of a version (or of such a tool) may not publish it. Ask a colleague with permission to publish.

## Compare versions

Under **Compare versions**, choose two versions. Instructions are shown line by line, with added lines marked + and removed lines marked -. The input schema and the output schema are shown the same way, line by line. Other fields (model alias, limits, tools, and whether each schema is none, declared or changed) are listed with their old and new values. **Version contract** shows any one version's schemas read-only; a Published version's schemas can never be changed.

## Archive an agent

**Archive agent** asks you to confirm. An archived agent leaves the list and the Studio picker. Its published versions stay readable, and workflows that already pin one keep working as pinned.

## Create and edit a tool

A tool is something an agent can call. Open the **Tools** tab and select **New tool**; the name must be unique in your tenant. In the editor you set:
- **Connector**: chosen from the connectors the platform has registered.
- **Connector source**: **Built-in connector** (below) or **Connection from a definition**. The second picks a connection that has an Active revision, then an operation of its definition's published version, and optionally a lower **Max records per call** (1 to 1,000), and optionally some **Fixed parameters**. The credential names come from the connection. If a version cannot run, a notice says why in plain words (for example, the connection has no Active revision).
- **Browser tools**: a connection with the Browser engine makes a browser tool. Choose the connection, then a browser operation (Planned ones cannot be chosen). For **Type into** you can tick **Type a secure value** to type a username or password from the connection's credential scope; there is no box for the secret, and it is typed only on the connection's start host. The editor shows the closed schema the model receives. See [Browser automation](/help/browser-automation).
- **Operation**: after you choose a connector, pick the operation the tool performs. Choosing one fills in the input schema for you, and you can then edit it. Whether the tool changes data comes from the operation: you never set it. **Planned** operations are listed but cannot be chosen: they are described only and cannot run yet. A tool saved without an operation on the HTTP connector shows the default, equest.
- **Input schema**: JSON describing the arguments the model may supply. The editor checks that it is valid JSON before you save.
- **Operation settings**: connector-specific settings, also JSON. Never put a secret here; the server refuses content that looks like one.
- **Credential target type** and **Credential scope name**: the **names** of a credential held by the Credential Broker. The Agent Hub never shows or accepts the secret itself. Fill in both or neither.

### Fixed parameters

Under the operation you can fix some of the parameters it declares. Choose a parameter, select **Fix this parameter** and enter its value. The value is typed by the parameter's declared type (a number, true or false, or one of the allowed values), and a fixed parameter is labelled **fixed**. The model is never offered a fixed parameter and cannot change it: the tool always sends your value. Use this to keep a tool narrow, for example always `status = open`. Never enter a secret as a fixed value: fixed values are stored as plain text and the server refuses one that looks like a secret, saying so. Fixed parameters are not secret storage: a fixed parameter can never be the one that carries the connector's credential (the API key's header or query parameter, or Authorization), and the editor refuses it with that explanation. The credential is leased from the Credential Broker's vault for each step and put on the request by the platform, so it is never part of a tool. If a value is not accepted (a name the operation does not declare, a wrong type, or a value outside the allowed list), the editor says which fixed parameter to change and nothing is saved. A published version shows its fixed parameters read-only in the Version history area, and they cannot change afterwards.

Publishing works as for agents. A tool marked **Changes data** (its operation can change data in the target system), or one that uses a credential scope, is higher risk, so the person who authored it cannot publish it: a second person must. The publish confirmation says so for such a tool. Tools marked **Changes data** also carry that badge in the Tools list.

If the server refuses a save or a publish with CONNECTOR_NOT_AVAILABLE (the connector has no Available operation at all) or OPERATION_NOT_AVAILABLE (the operation is Planned), the editor says so in plain words and nothing is changed. Choose an Available operation and try again.

## Credentials and the vault

A connector that needs a credential never holds it. The secret lives in the Credential Broker's vault, and the Agent Hub only ever names it.

- **Scope names are tenant-bound.** A connection names a credential target type and a credential scope name. The Broker resolves that name for your tenant only, so the same name in another tenant is a different credential. A scope name may use ASCII letters, digits and inner hyphens, 1 to 40 characters; anything else is refused with a plain message.
- **The secret is leased, not stored.** For each tool step the platform leases the credential from the vault, puts it on the request, and revokes the lease when the step ends. It is never in a connector definition, a connection, a tool, a prompt or a step output.
- **Test connection and the credential.** A test of an **Active** revision uses the leased credential, so it shows whether the credential works. A test of a **Draft** revision runs **without** the credential, so a 401 or 403 there is expected until the connection is published; it does not mean the secret is wrong. A **Cannot connect** result can also be a credential problem on the test runner, and an Admin can see the reason in the audit.
- **Fixed parameters are not for credentials.** A fixed parameter can never be the one that carries the credential: the API key header or query parameter, or Authorization for basic and bearer. The editor refuses it.
- **Authentication types.** The HTTP engine delivers API key, bearer and basic credentials. The `databaseLogin` type (placement `database-login`) is valid in a manifest but the HTTP engine refuses it at run time; it is for a relational engine that comes later.

## Archive and restore a tool

Only Admins see **Show archived**, **Archive** and **Unarchive** on the Tools tab. Archiving asks you to confirm. An archived tool leaves the list and cannot be added to an agent. An agent version that already has it is refused at publish, at promotion and at run time until the tool is unarchived. Nothing is deleted, and **Unarchive** restores it at once.

## Connectors and operations

The **Connectors** tab lists every connector with how many operations are **Available** and how many are **Planned**, its **engine** (the code that runs its operations) and its **source** (where its entry came from: built in at start, a migration, or a definition). Select a connector to see its operations in a table: the operation (its name, with its key under it), category, status, risk and a one-line description. Hover over or focus a description to read all of it.

- **Available** means the platform can run the operation now. **Planned** means it is described only: it cannot run yet, and a tool cannot use it.
- **High risk** marks operations that can run script, change browser storage or block the user. Select **Schema** on an operation that can change data in the target system and the panel says **Changes data**; an operation that only reads shows no such note.
- Workflow Studio's **Toolkit Action** step uses the same catalog: the author chooses a connector, then an operation, and the step's fields come from that operation. Planned connectors and operations are shown but cannot be chosen there either.
- Each row has a **Schema** button. It opens a panel with the operation's input and output schema, and a credential scope hint when it needs one. A hint is only a scope **name**; secrets are never typed into a tool. Closing the panel (Escape or Close) puts you back on the button.
- Above the table, **category chips** show how many operations each category has, with **High risk** as a chip of its own. Choose a chip to show only that category (choose it again to show all). Combine a chip with the search box and the status filter; if nothing matches, **Clear filters** brings every operation back. The filters are kept in the address, so a link or a reload shows the same view. **Platform features** lists what the connector's engine provides on its own, outside any single operation.

The catalog is data owned by the platform. You cannot add or change a connector or an operation from the Console. Developers add them as described in [Extending node types and connectors](/help/extending-node-types-and-connectors).

## Node types

The **Node types** tab is the reference for every step Workflow Studio can place: what it does, its properties (which are required, which accept {{ ... }} values), the outputs it produces, how it retries and fails, its limits and a worked example. It is a table (type, display name, category, a one-line description and whether a retry policy applies) with category chips and a search box above it; the filters are kept in the address. A row's **Details** button opens a panel with the properties, outputs, retry and failure behaviour, limits and example. The same reference opens from the palette in [Workflow Studio](/help/workflow-studio). Developers add a node type as described in [Extending node types and connectors](/help/extending-node-types-and-connectors).
## Use an agent in a workflow

In [Workflow Studio](/help/workflow-studio), an agent step picks an **agent** and then one **Published version**. If the agent has a newer Published version than the one pinned, the step shows a notice and a **Switch** button. The pin never moves by itself.


## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.
