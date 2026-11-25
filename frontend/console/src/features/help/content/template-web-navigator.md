# Web Navigator

The Web Navigator reaches a goal on a website: it opens the site, moves around, reads text and tables, and reports what it found. It works only on the site of the browser connection you give it. Copy it from [Start from a template](/help/start-from-a-template).

## What it does

You give it a goal and optional fields. It drives a browser one step at a time with the tools it was given, and returns whether it completed, the values and rows it read, the final address and notes. It does not guess: if a step fails, `completed` is false and the notes say where it stopped.

## What it needs

- **Exactly one approved Browser connection.** In the demo lab this is the lab supplier portal. See [Browser automation](/help/browser-automation).
- **Optionally, a Credential asset** for signing in. A Credential asset is a pointer to a vault login, never a stored password. Without one the agent cannot sign in.

## The tools

The template adds **8 browser tools**: open the browser, go to a URL, click, type text, get text, extract a table, wait for an element and take a screenshot. When you choose a Credential asset it adds **2 secure sign-in tools**: type the username and type the password. The model never chooses the asset, never sees the value, and the value is typed only on the connection's own site. On any other site the step is refused. Screenshots mask secrets.

## Input

| Field | Meaning |
| --- | --- |
| `goal` | What to achieve on the site, in plain words. Required. |
| `fields` | Extra values the goal refers to, for example a status filter. |

## Output

`completed`, `values`, `rows`, `finalUrl` and `notes`, in the envelope described in [Agent contracts](/help/agent-contracts).

## Limits

20 iterations, 64,000 context tokens, 4 tool calls per response and 30 per run step. You can change these when you use the template.

## Use it

1. Open **Build > Agent Hub > Templates**, choose **Use template** on Web Navigator, and pick a model alias.
2. Choose the Browser connection. If the site needs a sign-in, also choose the Credential asset (shared ones and those in the chosen project are listed).
3. Choose **Create draft agent**. Nothing is published. Existing tools for the same connection and operation are reused, and the rest are created as drafts.
4. **Publish the tools**, by a second person where the rules say so, then add them to the agent draft if the result says they are not added yet, and publish the agent. See [Agent Hub](/help/agent-hub).

## Worked example: the lab supplier portal

To sign in to the demo lab supplier portal and list the invoices available for download:

1. Create a Browser connection to the lab supplier portal and approve it. Create a Credential asset that points at the portal login (the buyer account `ap-clerk`).
2. Use the Web Navigator template, choose that connection and the Credential asset, and publish the tools.
3. Run the agent with this input:

```json
{
  "goal": "Sign in to the supplier portal and list the invoices available for download.",
  "fields": { "status": "all" }
}
```

The agent opens the portal, types the username and password with the two secure tools, opens the invoice list, extracts the table, and returns the rows under `rows`.

## If it is refused

Nothing is created when a choice is refused. The message names the problem: a connection of the wrong kind, a connection that is not approved or is archived, a Credential asset that was not found or belongs to another project, or a browser step the connection does not offer.
