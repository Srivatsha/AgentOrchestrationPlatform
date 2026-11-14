# Agent Hub

The **Agent Hub** (Build > Agent Hub) is where the building blocks of your workflows live: **agents**, the **tools** they may call, the **connectors** tools use, and the **node types** Workflow Studio offers. Agents and tools are reusable: you define one once, publish a version, and any number of workflows can use it.

You need permission to view agents to open the page. What you can change depends on your persona. Anything you cannot do is hidden, and the server checks every action again. See [Personas](/help/personas).

The page has four tabs, kept in the address so you can link to one:
- **Agents**: the agents in your tenant. You can create, edit, publish and archive them.
- **Tools**: the tools agents can call. You can create, edit and publish them; Admins and Project Owners can also archive them.
- **Connectors**: the connectors the platform has registered. Read only.
- **Node types**: the steps Workflow Studio can place on a canvas. Read only.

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

## Publish a version

1. Save the draft. You publish exactly what was saved, so **Publish** is available only when there are no unsaved changes.
2. Select **Publish version N** and confirm.

A published version can never be changed. To change an agent, save a new draft. Publishing a new version does not move any workflow: workflows pin an exact version.

If the page says the version **changed since you looked**, someone else saved or published in the meantime and nothing was published. Select **Reload**, look at what is there now, and publish again.

If the page says **a different person must publish it**, the agent has a tool that writes or uses a credential scope, and the author of a version (or of such a tool) may not publish it. Ask a colleague with permission to publish.

## Compare versions

Under **Compare versions**, choose two versions. Instructions are shown line by line, with added lines marked + and removed lines marked -. Other fields (model alias, limits, tools) are listed with their old and new values.

## Archive an agent

**Archive agent** asks you to confirm. An archived agent leaves the list and the Studio picker. Its published versions stay readable, and workflows that already pin one keep working as pinned.

## Create and edit a tool

A tool is something an agent can call. Open the **Tools** tab and select **New tool**; the name must be unique in your tenant. In the editor you set:
- **Connector**: chosen from the connectors the platform has registered.
- **Input schema**: JSON describing the arguments the model may supply. The editor checks that it is valid JSON before you save.
- **Operation settings**: connector-specific settings, also JSON. Never put a secret here; the server refuses content that looks like one.
- **Side effect**: **Read only**, or **Write** when the tool changes something outside the platform.
- **Credential target type** and **Credential scope name**: the **names** of a credential held by the Credential Broker. The Agent Hub never shows or accepts the secret itself. Fill in both or neither.

Publishing works as for agents. Because a tool that writes, or uses a credential scope, is higher risk, the person who authored it cannot publish it: a different person must.

## Archive and restore a tool

Admins and Project Owners see **Show archived**, **Archive** and **Unarchive** on the Tools tab. Archiving asks you to confirm. An archived tool leaves the list and cannot be added to an agent. An agent version that already has it is refused at publish, at promotion and at run time until the tool is unarchived. Nothing is deleted, and **Unarchive** restores it at once.

## Use an agent in a workflow

In [Workflow Studio](/help/workflow-studio), an agent step picks an **agent** and then one **Published version**. If the agent has a newer Published version than the one pinned, the step shows a notice and a **Switch** button. The pin never moves by itself.
