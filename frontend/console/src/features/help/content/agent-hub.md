# Agent Hub

The **Agent Hub** (Build > Agent Hub) is where the building blocks of your workflows live: **agents**, the **tools** they may call, the **node types** Workflow Studio offers. Agents and tools are reusable: you define one once, publish a version, and any number of workflows can use it.

You need permission to view agents to open the page. What you can change depends on your role. Anything you cannot do is hidden, and the server checks every action again. See [Access](/help/access).

The page has four tabs, kept in the address so you can link to one:
- **Agents**: the agents in your tenant. You can create, edit, publish and archive them.
- **Templates**: ready-made starter agents the platform ships. You copy one into your tenant as a Draft, then publish it. See [Start from a template](/help/start-from-a-template), and the pages for the [Document Extractor](/help/template-document-extractor), [Validator](/help/template-validator), [Classifier / Router](/help/template-classifier-router) and [Summarizer / Reporter](/help/template-summarizer-reporter). Data Fetcher and Web Navigator are Planned until their engines exist. The browser engine is built, but the Web Navigator template waits for the next set of starter agents.
- **Tools**: the tools agents can call. You can create, edit and publish them; only Admins can archive them.
- **Node types**: the steps Workflow Studio can place on a canvas, with their properties, outputs and limits. See [Node types](#node-types). Nothing here can be edited.

Connections are not in Agent Hub. They live under **Configure > Connections** (for tenant and project administrators): the connections and the **+ Add connection** wizard (see [Add a connection](/help/add-a-connection) and [Connections](/help/connections)), and under **Advanced** the connector definitions (see [Connector definitions](/help/connectors), [Import an API description](/help/import-connector) and [Results and artifacts](/help/connector-results)) and the built-in connector catalog. Old Agent Hub links to them still work.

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

1. Open the **Agents** tab and select **New agent** (top right of the page).
2. Enter a name and a description, and choose the project (or Tenant-wide). Select **Create agent**.
3. The editor opens. Fill in the **Instructions**, choose the tools, set the limits, and select **Save draft**.

## Edit an agent

An open agent is a page of its own. At the top, a **breadcrumb** (*Agent Hub / Agents / the agent's name*) takes you back to the list: select **Agents** or **Agent Hub**. Under it, one white header holds the agent's name with a **status chip**, a one-line summary (description, project, owner) and the actions at the right: **Archive**, **Save draft** and **Publish**. The chip says where things stand in plain words: *Published · v1*, *Draft v2 · not published*, *Draft v2 · unsaved changes*, or *Draft v2 · waiting for approval*. Saving always starts the next version as a new draft; a published version never changes. A quiet line under the header says what saving does, for example *Changes are saved as version 2. Publishing needs a second person when a tool writes data or uses a credential.*

The page is split into short sections, shown as tabs attached to the bottom of the header (the selected tab has a red underline). To the right of the section is a **Details** card: the agent's ID (it never changes), project, owner, the published version, how many workflows use the agent when that is known, and a **Version history** link that opens the history below. Fields you can change have a white box with a clear border that darkens when you point at it and is outlined when you click in; on a published version, or when you only have view permission, fields are greyed and a **read only** note says why:

- **Basics**: the agent's **Name** and **Description** (you can edit both), and the **Model**. A name such as `standard` is turned into a real model by [Models](/help/models); leave it empty for the default. **Renaming takes effect as soon as you save and keeps the agent's ID**, so workflows that use the agent are not affected; a rename is not versioned and does not need a publish. If you change only the name or description, the button reads **Save changes** and saves just those; your draft is left as it was. If one part saves and the other is refused, the page says which part was saved ("Name and description saved." or "Draft saved.") and why the other was not, and reloads so what you see is what the server holds.
- **Agent instructions**: what the agent is told to do and how to answer.
- **Input and output** (optional): the named fields a workflow gives the agent, and the fields it answers with, each as a **field list** (name, type, required, description). Open **More options** on a field for allowed values, a pattern, length or number limits, "may be empty", and "refuse fields that are not listed". Fields can be nested to any depth, and every starter template's schema opens in the list. Anything the list does not edit is kept as written and listed under the field. **Load example** fills in a Document Extractor or Validator starting point. Schemas are frozen when the version is published. See [Agent contracts](/help/agent-contracts).
- **Tools**: everything the agent may use, in one list: connections such as Browser and SQL are used directly, and single tools are for REST APIs and older agents (only Published, non-archived tool versions are offered). See [The Tools tab](#the-tools-tab).
- **Limits**: how many steps one run may take, how much text the agent may hold, and the **tool-call limits** (the most tool calls in one model response and in one run step). A call the platform refuses, or one that is malformed or names an unknown tool, still counts, and so does handing back an answer that has an output schema, so leave room. A tenant maximum can lower the limits further; Admins see that maximum next to the fields.
- **Advanced**: the same input and output schemas as JSON text. Edit either the list or the text; they are one schema, so nothing is lost when you switch.

**Save draft** and **Publish** are in the header. A button that is not available says why when you point at it, for example *No changes to save* or *Save your changes first: you publish exactly what was saved*. While a request runs, the button shows **Saving...** and cannot be pressed twice.

Below the sections, **Version history** and **Where this agent is used** are closed until you open them.

## Publish a version

1. Save the draft. You publish exactly what was saved, so **Publish** is available only when there are no unsaved changes; until then the button says why when you point at it.
2. Select **Publish version N** and confirm.

After publishing, a **Published, with a warning** notice can appear. It means the version is published, and it says: *This agent can read connector data and also change data with another tool. Check that its instructions cannot be used to copy data out.* Read the instructions once more to be sure nobody could use the agent to copy data read from a connection into the system its other tool changes. The warning does not block anything and needs no action to dismiss.

A published version can never be changed. To change an agent, save a new draft. Publishing a new version does not move any workflow: workflows pin an exact version.

If the page says the version **changed since you looked**, someone else saved or published in the meantime and nothing was published. Select **Reload**, look at what is there now, and publish again.

If the page says **a different person must publish it**, the agent has a tool that writes or uses a credential scope, and your tenant requires a second person, so the person who made that version may not publish it (an Admin can turn this off: see [Access](/help/access#approval-rule)). Having authored a tool the agent uses no longer stops you publishing the agent. The chip then reads *Draft v2 · waiting for approval*. Ask a colleague with permission to publish.

## Compare versions

Open **Version history** and, under **Compare versions**, choose two versions. Instructions are shown line by line, with added lines marked + and removed lines marked -. The input schema and the output schema are shown the same way, line by line. Other fields (model alias, limits, tools, and whether each schema is none, declared or changed) are listed with their old and new values. **Input and output of a version** shows any one version's schemas read-only; a Published version's schemas can never be changed.

## Archive an agent

**Archive agent** asks you to confirm. An archived agent leaves the list and the Studio picker. Its published versions stay readable, and workflows that already pin one keep working as pinned.

## Create and edit a tool

A tool is something an agent can call. Open the **Tools** tab and select **New tool**; the name must be unique in your tenant. In the editor you set:
- **Connector**: chosen from the connectors the platform has registered.
- **Connector source**: **Built-in connector** (below) or **Connection from a definition**. The second picks a connection that has an Active revision, then an operation of its definition's published version, and optionally a lower **Max records per call** (1 to 1,000), and optionally some **Fixed parameters**. The credential names come from the connection. If a version cannot run, a notice says why in plain words (for example, the connection has no Active revision).
- **Browser tools**: a connection with the Browser engine makes a browser tool. Choose the connection, then a browser operation (Planned ones cannot be chosen). For **Type into** you can tick **Type a secure value** to type a username or password from a **Credential asset** (pick one from the Assets of the tool's project or shared ones); there is no box for the secret, the model never chooses the asset, and it is typed only on the browser connection's own site (its start URL). The editor shows the closed schema the model receives. See [Browser automation](/help/browser-automation).
- **Operation**: after you choose a connector, pick the operation the tool performs. Choosing one fills in the input schema for you, and you can then edit it. Whether the tool changes data comes from the operation: you never set it. **Planned** operations are listed but cannot be chosen: they are described only and cannot run yet. A tool saved without an operation on the HTTP connector shows the default, equest.
- **What the model can send**: the named fields the model may fill in when it calls the tool, as a field list. The same schema is available as JSON text under **Advanced**, which is checked for valid JSON before you save.
- **Settings**: connector-specific settings, as JSON (**Operation settings**). Never put a secret here; the server refuses content that looks like one.
- **Credential target type** and **Credential scope name**: the **names** of a credential held by the Credential Broker. The Agent Hub never shows or accepts the secret itself. Fill in both or neither.

### Fixed parameters

Under the operation you can fix some of the parameters it declares. Choose a parameter, select **Fix this parameter** and enter its value. The value is typed by the parameter's declared type (a number, true or false, or one of the allowed values), and a fixed parameter is labelled **fixed**. The model is never offered a fixed parameter and cannot change it: the tool always sends your value. Use this to keep a tool narrow, for example always `status = open`. Never enter a secret as a fixed value: fixed values are stored as plain text and the server refuses one that looks like a secret, saying so. Fixed parameters are not secret storage: a fixed parameter can never be the one that carries the connector's credential (the API key's header or query parameter, or Authorization), and the editor refuses it with that explanation. The credential is leased from the Credential Broker's vault for each step and put on the request by the platform, so it is never part of a tool. If a value is not accepted (a name the operation does not declare, a wrong type, or a value outside the allowed list), the editor says which fixed parameter to change and nothing is saved. A published version shows its fixed parameters read-only in the Version history area, and they cannot change afterwards.

An open tool is a page of its own, laid out like an agent page. A **breadcrumb** (*Agent Hub / Tools / the tool's name*) takes you back to the list. One white header holds the name, a **status chip** (*Published · v1*, *Draft v2 · unsaved changes*, *Draft v2 · waiting for approval*, *Archived*), a one-line summary and the actions at the right: **Archive** (Admins), **Save draft** and **Publish**. A button that is not available says why when you hover it, and a screen reader reads the reason. Underline tabs hang off the header: **Basics** (the connector and operation), **Input** (what the model can send), **Settings** (operation settings and the credential, by name) and **Advanced** (the input as JSON). A **Details** card beside the sections shows the tool ID (it never changes), the project, the published version with its date, and how many agents use it. A quiet line under the header says what saving does. Publishing works as for agents. A tool marked **Changes data** (its operation can change data in the target system), or one that uses a credential scope, is higher risk, so the person who authored it cannot publish it: a second person must. The publish confirmation says so for such a tool. Tools marked **Changes data** also carry that badge in the Tools list.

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

The **Built-in catalog** (Configure > Connections > Advanced) lists every connector with how many operations are **Available** and how many are **Planned**, its **engine** (the code that runs its operations) and its **source** (where its entry came from: built in at start, a migration, or a definition). Select a connector to see its operations in a table: the operation (its name, with its key under it), category, status, risk and a one-line description. Hover over or focus a description to read all of it.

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


## Capabilities in a run

An agent version that declares **capabilities** (Browser or SQL on one connection, or Calculate) can use them in a run. The model is offered one action for each operation the version allows and the platform has switched on, named after the capability and the operation, for example `browser_click`, `sql_read_table` or `calculate_evaluate`. The model never sees or chooses a connection, a host, a login or a vault name, and for SQL it sees the names and descriptions of the approved queries and tables, and each query's parameter names and types, never the SQL text. The limits on tool calls per version count capability actions too.

Before every action the project's link is checked, exactly as for a tool: if the project has no approved link to the connection, or its link does not allow the operation, the step stops with a plain message (for example "This project cannot use Vendor Portal"). Calculate has no connection, so it needs no link. SQL stays read-only. The browser closes at the end of the step.

If the version fixed a **Credential asset** for typing a login, the model can ask the browser to type the stored username or password, and nothing else: the value goes from the vault straight into the page and is never in an argument, a result, a log or the audit trail. Before typing, the platform checks again that the asset is a Credential asset of this connection's login that this project can use; if not, the step stops.

Everything the model reads, a page, a table cell or a query result, is untrusted text. It cannot add an action, widen one or change the connection. The audit trail shows which capability each browser and SQL event belonged to. An operation the platform has switched off is not offered, even to a version that was published with it, and one switched off while a step runs stops that step (`CAPABILITY_OPERATION_DISABLED`). Capability actions use the newest Published version of the connection's connector definition at the time the step starts (publishing a definition needs a second person), and a project link that selects operations still limits what is allowed. You add them on the agent's **Tools** tab (see [The Tools tab](#the-tools-tab)), and Workflow Studio shows what an agent step can use (see [Workflow Studio](/help/workflow-studio)).

## The Tools tab

Open an agent, then the **Tools** tab. It is **one list** of everything this version may use, and the number on the tab counts every row. There are two kinds of row.

- **Connections** such as Browser and SQL, and Calculate, are used directly. A row reads like *SQL on DemoLab ERP · Read a table, Approved query* or *Browser on Vendor Portal · Read text, Click (changes data)*: the kind of connection, the connection it uses, and the actions allowed. Actions that change data in the other system are in bold, in the warning colour and marked *(changes data)*; any action the platform has turned off is marked *(turned off)*; a stored login is shown as *Sign in with "name"*. A connection type the platform cannot run yet is greyed out and says so. Everything in these rows, and every name, action and description in the dialog, comes from the platform's list, so a kind of connection the platform adds later appears here without a new release.
- **Single tools** are for REST APIs and for older agents. A row reads like *demolaberp_read_invoices v1 · single tool*, pinned at the version shown, and has **Remove**.

**Add** asks **What should this agent use?**
1. **A connection** (Browser, SQL or Calculate) opens **Add a connection**. Choose the **Type**; one this agent already uses cannot be added again, because each kind uses **one connection only**, so edit the existing row instead. Choose the **connection** (only approved connections of the matching kind are offered; Calculate needs none). Tick the **actions** the agent may use: read actions are ticked for you, actions marked **Changes data** start unticked, and an action the platform has turned off is not offered. Browser only: an optional **Sign in with** login, picked from the Credential assets of this project or shared ones that match the connection. You choose the login here; the agent never sees or picks it.
2. **A REST API tool** shows the tools that have a Published version and are not archived. Pick one and it is pinned at that version.

When any action changes data, or a login is chosen, a notice says **a second person must publish this version**. The person who made it cannot publish it, unless your tenant has turned off **Require a second person**: then you can publish it yourself and the page says **Approved by you (a second person is not required in this tenant)**.

**Edit** and **Remove** change the draft only. Nothing is saved until you press **Save draft**. If the platform refuses a connection on save (for example it was archived), nothing is saved, the tab opens, and the reason is written under the row and beside the field it belongs to.

**Replace.** A single tool that runs against a connection a kind of connection now covers offers **Replace with a connection**. It opens the dialog filled in from the tool's connection and action. Press **Replace** in the dialog and the connection is added to the draft and the single tool comes off it, in one step. This changes the draft only: it is never published, and you can leave without saving to undo it. Tools are not converted automatically, and single tools keep working when you leave them as they are.

## Calling other agents

An agent can hand a job to another agent, the way it uses a tool. Open the agent, then the **Tools** tab: the section **Agents this agent may call** lists the agents it may call. Each row shows the agent, its version, its kind, and what it **reads** and **returns**, taken from that agent's own input and output fields. You cannot change them here.

**+ Add an agent** (on a draft only) opens a list you can search. An agent you can add has **Add**. One you cannot is greyed out with a short word and a reason, for example **Can write** (an agent that changes data cannot be called, because a retried step would repeat the change) or **Not published**. A published version is read only; change the agent to start a new draft. Adding or removing an agent takes effect on the draft at once, and **Save draft** never undoes it.

A called agent shares the step's limits: its model turns and tool calls count against the same allowance as the agent that called it, and agents may call each other only a few levels deep (3 at most; a tenant Admin can lower it under **Settings**). The section says so in one line: the agent's model turns and tool calls are shared by every agent it calls. So give the agent enough **Max iterations**: when it has agents to call and its Max iterations is low (below 3 turns for each agent it may call, plus 2), the section suggests a higher number. This is a suggestion only; nothing is blocked. A call that would loop back to an agent already in the chain is refused. A workflow step that uses the agent shows what it can call under **Can call**.

The Agents list has a **Kind** column and a **Calls** column ("2 agents", or a dash). When more than one kind is available, a filter above the table narrows the list by kind, and **New agent** first asks which kind to create.

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
