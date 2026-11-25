# Models

The **Models** page (Configure > Models) is where your tenant decides which AI model answers each request, and which provider keys are used to pay for the calls. Agents and workflows never name a real model. They name an **alias** such as `standard` or `high-accuracy`, and this page says what that alias means today. Changing it takes effect on the next call, with no change to any agent or workflow.

You need the permission to manage LLM settings to open the page. Changing the routing table, the project-keys setting and the tenant default keys also needs the Admin persona. Without it you see the table but no buttons, and a note says why. See [Personas](/help/personas).

The page has three tabs:
- **Models**: the routing table, with **New route** (at the top right of the page), **Edit** and **Delete**.
- **Keys**: the **Require project keys** setting and the tenant default provider keys.
- **Usage**: tokens and cost across every project. It shows only if you have the permission to view usage.

## The routing table

The page lists every route. A route is either an **Alias** (a name an agent or workflow uses) or a **Complexity hint** (a rough size of the task that Studio chat chooses by itself). Each route shows its **fallback chain**, in order:

- **Order:** 1 is tried first. If that model fails or its provider is unavailable, the next enabled entry is tried.
- **Provider and model id:** the real model that answers.
- **Context window:** how much text the model accepts, when known.
- **In / 1K and Out / 1K:** the price in US dollars per 1,000 input and output tokens, used to work out the cost shown in usage reports.
- **Enabled:** a disabled entry is skipped.

## Switch the model behind an alias

1. Find the alias, for example `standard`, and select **Edit**.
2. Change the **Model id** (and provider, prices or context window if they differ) of the entry you want.
3. Select **Save route**.

The save replaces the whole chain, so what you see in the dialog is exactly what is stored. The next call that uses the alias goes to the new model.

## Fallback chains

In the edit dialog, **Add entry** adds a model to the end, **Up** and **Down** change the order, and **Remove** takes an entry out. A chain has between 1 and 10 entries and at least one must be enabled. Prices are from 0 to 1000.

## Create or delete a route

- **New route** asks for a type (Alias or Complexity hint), a name (letters, digits, dots, dashes and underscores) and a chain. A name that already exists is refused.
- **Delete** asks you to confirm. Agents or workflows that use a deleted alias are refused until it exists again, so check first.

## Secret-health badge (Admins)

Admins may see a badge in the page header, and a dot on **Configure > Models** in the left menu on every page. **Key rotation needed (n)** (amber) means a secret key set has one key left or a key past its maximum age. **Key refresh refused (n)** (red) means a new version of a key set broke the rotation rules, so the services kept their last good keys. Select the badge to see the affected secret names and why; values are never shown. Nothing appears when all secrets are healthy. How to rotate, step by step: [Rotate secret keys](/help/key-rotation).

## Provider keys

A **provider key** is the secret that lets the platform call a provider such as Anthropic or OpenAI. There are two kinds:

- **Project keys**, on each project's **AI keys** tab (see [Projects](/help/projects#ai-keys-and-usage)). Calls made for a project use its key, so cost is counted per project.
- **Tenant default keys**, on this page. A project that has no key of its own for a provider uses the tenant default.

Keys are **write-only**. After you save a key you cannot view or copy it again, not even as an Admin. The page shows only whether it is **Set**, its last four characters, when it last changed and how it is stored. To change a key, paste a new one to replace it. To remove it, select **Delete** and confirm. The key field is hidden while you type, and it is emptied as soon as you save.

If the page says **Key storage is not configured**, the server has neither a secrets vault nor a key-encryption key, so it cannot store keys safely and setting one is disabled. Ask whoever runs the platform to configure it.

If you try to delete or replace a key and the page says **This key is kept in Vault, and Vault isn't set up on this server**, the key was stored in Vault but this server cannot reach Vault now. The key is left as it is. Ask an administrator to configure Vault on this server, then try again.

## Require project keys

The **Require project keys** setting is off by default. When it is on, a project with no key of its own is refused and the tenant default key is not used for it. Turn it on when each project must be billed to its own account.

## Usage across projects

If you may view usage, the page ends with a tenant-wide report of tokens and cost by project and model. Choose the **From** and **To** dates (days are UTC; the default is the last 30 days and the most is 366). The last row is the total. A project's own report is on its **Usage** tab.

## Agents that call tools

An agent step that calls tools uses the same aliases and the project's own provider key, the same as any other model call. Each model turn is routed, redacted, budgeted and counted separately. How many tool calls an agent may make is a limit on its version, not a model setting; see **Workflow Studio**.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
