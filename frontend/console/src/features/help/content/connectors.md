# Connector definitions

> **Most people never need this page.** To connect to a service, use [Add a connection](/help/add-a-connection): the wizard writes the definition for you and it is approved together with the connection. The definition is shown only under the connection's **Advanced** tab. This page is for developers, and for definitions that existed before the wizard.

A **connector definition** describes an HTTP API once: its base settings, how it signs in, and the **operations** an agent tool may call. You find the standalone screen under **Configure > Connections > Advanced > Definitions**. Definitions only describe an API; the address and the credential live in a [connection](/help/connections). A definition that a wizard connection owns cannot be published here: it is approved together with its connection. A definition can also use the **Browser** engine, which has no operations of its own: see [Browser automation](/help/browser-automation).

You need permission to view agents to look. Creating and editing needs permission to manage connectors; publishing needs permission to publish connectors. Anything you cannot do is hidden, and the server checks again.

## The list

Each row shows the definition's name, key, its status chip (**Draft**, **Published**, **Deprecated** or **Archived**) and its latest version. Search by text or filter by status. Archived definitions are shown only when you ask for them.

## Create or import

- **New definition** asks for a key (lower case letters, digits and underscores) and a name, then opens an empty draft.
- **Import** reads a file or pasted text. See [Import an API description](/help/import-connector).

## Edit a draft

A definition has numbered versions. Only a **draft** can be edited. The editor has a **form** view and a **JSON** view of the same content; the JSON view refuses text that is not a JSON object. If the server refuses a save, each invalid path is listed with its message.

Operations show **Changes data** only for operations that can change data in the target system. You never type that in: it comes from the operation's HTTP method.

## Publish, compare, deprecate, archive, export

- **Publish** makes the saved draft a published version that can no longer change. While your tenant requires a second person, the author of a version cannot publish it: **Another person with publish rights must publish this version.**
- If the page says the version **changed since you looked**, someone else saved in the meantime. Reload and try again.
- **Compare versions** shows the two manifests line by line, added lines marked + and removed lines marked -.
- **Deprecate** warns people off a version without stopping tools that already use it. **Archive** (of a version or the whole definition) asks you to confirm.
- **Export** downloads a version's manifest as a JSON file.

Names, descriptions and icons are shown as plain text. An icon is chosen from a fixed list; an unknown icon key shows the default icon.
