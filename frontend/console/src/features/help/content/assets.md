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
- **Credential:** a pointer made of a **Credential target type** and a **Credential scope name** (for example a target type such as `Salesforce` and a scope such as `read-only`). It never holds a secret: the secret stays in the vault. A **browser tool** names a Credential asset to type a username or password into a page (see [Browser automation](/help/browser-automation#secure-text-a-credential-asset)). The tool can pick Credential assets that are shared or belong to its own project; the model never chooses one.

## Create an asset

1. Select **New asset**.
2. Enter a **Name** and choose a **Type**.
3. For a credential, enter the target type and scope name. For anything else, enter the **Value**.
4. Select **Create asset**. The form checks the value against the type before sending, and tells you what is wrong (for example that an Integer needs a whole number or that Json is invalid).

New asset only creates. If the name already exists in that scope you get a message saying so, and your existing asset is not overwritten. Use **Edit** on the existing row instead.

Created on a project's **Assets** tab (Configure > Projects), an asset belongs to that project. Created on the **Shared** entry at the top of the Projects page, it is a tenant default. Assets no longer have their own item in the left menu, and an old `/assets` link opens the selected project's Assets tab, or **Shared** when no project is chosen.

## Secret Text assets

Tick **Secret** on a Text asset when its value should not be seen again after it is saved, for example a webhook address or a signing token that is not a login.

- **Write-only.** The value is never shown again: not in the list, not in the edit form and not in run step details. The list shows **Secret value hidden**. There is no reveal or copy control.
- **Replace it.** Select **Edit**, type a new value and save. Leave the value empty to keep the stored one.
- **At least 8 characters.** A secret value must be at least 8 characters. A shorter one is refused. If you tick **Secret** on an existing asset without typing a new value and its stored value is shorter than 8 characters, the save is refused too, and you need to enter a longer value.
- **Make it not secret.** Untick **Secret** and enter a new value in the same save. The old value can never be shown, so a new one is required.
- **Not for passwords or API keys.** Use a Credential asset for those. The Credential Broker holds them, and a secret Text asset is not a credential store.
- **A limit to know.** The value is hidden in the Console, but the workflow engine still stores it with the run's history, as it does for any value a step receives.

## Edit an asset

Select **Edit** on a row. The name, type and scope are fixed. Only the value, or a credential's pointer, changes. Select **Save changes** to apply it.

## Delete an asset

1. Select **Delete** on the row.
2. Confirm. The dialog names the asset and its scope and warns that workflows looking it up by name will stop finding it.

If the delete fails, an error is shown above the list.

## If you cannot see New asset, Edit or Delete

Your personas do not include the permission to manage assets. See [Getting started](/help/getting-started#personas-and-what-each-can-do).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.
