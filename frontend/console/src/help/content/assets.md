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
- **Credential:** a pointer made of a **Credential target type** and a **Credential scope name** (for example a target type such as `Salesforce` and a scope such as `read-only`).

## Create an asset

1. Select **New asset**.
2. Enter a **Name** and choose a **Type**.
3. For a credential, enter the target type and scope name. For anything else, enter the **Value**.
4. Select **Create asset**. The form checks the value against the type before sending, and tells you what is wrong (for example that an Integer needs a whole number or that Json is invalid).

New asset only creates. If the name already exists in that scope you get a message saying so, and your existing asset is not overwritten. Use **Edit** on the existing row instead.

Created on the main Assets page with **All projects** chosen, an asset is a tenant default; with a project chosen in the page's project picker, it belongs to that project. Created on a project's Assets tab, it belongs to that project.

## Edit an asset

Select **Edit** on a row. The name, type and scope are fixed. Only the value, or a credential's pointer, changes. Select **Save changes** to apply it.

## Delete an asset

1. Select **Delete** on the row.
2. Confirm. The dialog names the asset and its scope and warns that workflows looking it up by name will stop finding it.

If the delete fails, an error is shown above the list.

## If you cannot see New asset, Edit or Delete

Your personas do not include the permission to manage assets. See [Getting started](/help/getting-started#personas-and-what-each-can-do).
