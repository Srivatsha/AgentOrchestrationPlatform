# Assets

Assets are named configuration values that workflows look up by name, such as a base URL, a retry limit, a feature switch or a sample JSON body. Any signed-in user can see the list. Creating, editing and deleting need the permission to manage assets.

**Credential assets hold pointers, never secrets.** A credential asset records which credential a workflow may ask for (a target type and a scope name). The secret itself lives in the platform's Credential Broker. You never type a secret here, and the Console never shows one.

## The assets list

The list shows each asset's name, its **Scope**, its type and a preview of its value. A credential row shows only its pointer.

- **Tenant default:** applies to every project in your tenant.
- **Project:** belongs to one project and takes the place of a tenant default with the same name for that project.

The same name can exist once as a tenant default and once per project. They are separate rows.

## Asset types

- **Text:** any text.
- **Integer:** a whole number, for example `42`.
- **Bool:** true or false.
- **Json:** a valid JSON value, for example `{"a": 1}`. In the list, the value is coloured by kind (names, text, numbers, true or false, null).
- **Credential:** a pointer to a login in the vault. You name it and choose the **Connection** it is for. It never holds a secret: the secret stays in the vault. A **browser tool** names a Credential asset to type a username or password into a page (see [Browser automation](/help/browser-automation#secure-text-a-credential-asset)). The tool can pick Credential assets that are shared or belong to its own project; the model never chooses one.

## Create an asset

1. Select **New asset**.
2. Enter a **Name** and choose a **Type**.
3. For a credential, choose the **Connection** it is for. The list shows connections that have a login, by name. A line under it says **Uses the login of** that connection. For anything else, enter the **Value**.
4. Select **Create asset**. The form checks the value against the type before sending, and tells you what is wrong (for example that an Integer needs a whole number or that Json is invalid).

New asset only creates. If the name already exists in that scope you get a message saying so, and your existing asset is not overwritten. Use **Edit** on the existing row instead.

Created on a project's **Assets** tab (Configure > Projects), an asset belongs to that project. Created on the **Shared** entry at the top of the Projects page, it is a tenant default. Assets no longer have their own item in the left menu, and an old `/assets` link opens the selected project's Assets tab, or **Shared** when no project is chosen.

## The Credential form

A Credential asset asks only two things: a **Name** and the **Connection** it is for.

- **Connection:** pick a connection that has a login (a Browser, SQL Server or Mailbox connection, or any connection with a credential). The platform fills in the target type and scope name from that connection. You do not type them.
- **Advanced** (closed by default) shows the **Credential target type** and **Credential scope name**. Open it to name a pair yourself, for example one a platform team stored. If you change either one, the **Connection** choice is cleared, because the pair no longer comes from a connection.
- If no connection has a login yet, the form says so. Create a login (**New login**) while you create a connection (see [Add a connection](/help/add-a-connection#sign-in-logins-by-name)), or open **Advanced**.
- **Edit** a Credential asset and the form chooses the connection whose login matches, when there is one.

The asset is still a pointer only. The user name and password are never entered or shown in the Console: your vault team stores them in the vault. A login is changed in the vault (there is no Replace password); the platform reads it from there at run time.

## Credential asset kind, usage and project logins

Under **Advanced**, a Credential asset has a **Kind**: **Not stated**, **Username and password**, **Microsoft 365 app** or **API credential**. The kind is a label that decides where the asset is offered: when a project is linked to a connection, only logins of a kind that fits that connection are listed (a Microsoft 365 mailbox accepts only a **Microsoft 365 app**, never a plain password). **Not stated** is what older assets have. Pointing an asset at a different pair, changing its kind, moving it or deleting it is refused while a project link uses it; the message names the connections.

**View** (on a Credential row) opens the **Credential asset** view:

- **Name** and **Kind**.
- **Username and password: Never shown.** The platform never takes or reads back a login's values, so no user name is shown.
- **Vault status.** **In the vault**, **Not in the vault yet**, **Not checked yet** or **Could not check**, with **Check the vault now**. It asks whether the entry exists and nothing more. If the server limits how often you may check, the sentence it sends is shown.
- **Last changed**, with who changed it.
- **Signs in to these connections**: each connection or project link that uses the login, with its status (**Approved** or **Waiting for approval**). One service account can sign in to a server, a database and a mailbox; it reaches only the connections listed here, each approved by a second person, and it can never be pointed at another host.

Who sees where a login is used: for a project login, the members of that project and tenant administrators; for a shared login, people who hold the permission to manage assets, to manage connections or to publish connections, and tenant administrators. Anyone else sees the note **You do not have access to where this login is used.** and no vault status.

**Project logins.** When you create a **New login** while linking a project (see [Project connections](/help/project-connections)), it is created as a Credential asset in that project (**Belongs to: This project**) or shared (**Shared**, which needs permission to manage connections), with the kind the connection accepts, and listed in the picker. The form then shows **Store this login in your vault at** the entry name, with **Copy** and the **fields** to store; give both to your vault team. A project administrator may create such a login for the project.

## Secret Text assets

Tick **Secret** on a Text asset when its value should not be seen again after it is saved, for example a webhook address or a signing token that is not a login.

- **Write-only.** The value is never shown again: not in the list, not in the edit form and not in run step details. The list shows **Secret value hidden**. There is no reveal or copy control.
- **Replace it.** Select **Edit**, type a new value and save. Leave the value empty to keep the stored one.
- **At least 8 characters.** A secret value must be at least 8 characters. A shorter one is refused. If you tick **Secret** on an existing asset without typing a new value and its stored value is shorter than 8 characters, the save is refused too, and you need to enter a longer value.
- **Make it not secret.** Untick **Secret** and enter a new value in the same save. The old value can never be shown, so a new one is required.
- **Not for passwords or API keys.** Use a Credential asset for those. The Credential Broker holds them, and a secret Text asset is not a credential store.
- **A limit to know.** The value is hidden in the Console, but the workflow engine still stores it with the run's history, as it does for any value a step receives.

## Edit an asset

Select **Edit** on a row. The name, type and scope are fixed. Only the value, or a credential's pointer (its connection, or the pair under Advanced), changes. Select **Save changes** to apply it.

## Delete an asset

1. Select **Delete** on the row.
2. Confirm. The dialog names the asset and its scope and warns that workflows looking it up by name will stop finding it.

If the delete fails, an error is shown above the list.

## If you cannot see New asset, Edit or Delete

Your personas do not include the permission to manage assets. See [Getting started](/help/getting-started#personas-and-what-each-can-do).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.
