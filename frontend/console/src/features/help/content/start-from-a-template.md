# Start from a template

A **template** is a ready-made agent that the platform ships. Instead of writing instructions and schemas from nothing, you copy a template into your tenant, choose a model, and get a Draft agent you can read, change and publish. Templates are in **Build > Agent Hub > Templates**.

## What the gallery shows

Each card shows the template's name, category and description, the tools it uses, a one-line summary of its input and output fields (a trailing `*` means the field is required), and a status badge. **Preview** opens the full template read only: its purpose, its instructions, its input and output schemas, its limits and its tools. Anyone who can open the Agent Hub can browse and preview.

| Template | What it does | Status |
| --- | --- | --- |
| Document Extractor | Reads an invoice or credit note and returns typed fields. See [Document Extractor](/help/template-document-extractor). | Available |
| Validator | Checks data against reference data and rules and gives a verdict with reason codes. See [Validator](/help/template-validator). | Available |
| Classifier / Router | Puts an item into exactly one of the categories you supply. See [Classifier / Router](/help/template-classifier-router). | Available |
| Summarizer / Reporter | Writes a short title and body for a stated audience. See [Summarizer / Reporter](/help/template-summarizer-reporter). | Available |
| Data Fetcher | Answers a request for data by reading from your approved SQL Server connections. See [Data Fetcher](/help/template-data-fetcher). | Available |
| Web Navigator | Reaches a goal on a website through an approved Browser connection. See [Web Navigator](/help/template-web-navigator). | Available |

## Planned templates

A template is **Planned** while an engine it needs is not registered on this platform. A Planned card says which engine is missing, and its **Use template** button is disabled with that reason. When the engine is registered, the template becomes Available without any change on your side. **Data Fetcher** (the relational engine) and **Web Navigator** (the browser engine) are both Available now. Reading documents and files with the Data Fetcher waits for the files engine.

## Use a template

Choose **Use template** on an Available card (you need the `agents.manage` permission; without it the button is disabled and says so).

1. **Model alias** (required). Templates ship with no model, so you choose one. Admins pick from the configured aliases; for anyone else the alias is typed. See [Models](/help/models).
2. **Name** (optional). Blank uses the template's name.
3. **Project**. The project you have selected is preselected; **All projects (tenant-wide)** is an explicit choice.
4. **Connections** (Data Fetcher and Web Navigator only). Pick the approved connections the agent should use: one to five SQL Server connections for the Data Fetcher, exactly one Browser connection for the Web Navigator. The Web Navigator also takes an optional **Credential asset** for signing in; only its name is sent, never a value. Only connections of the right kind that are not archived and have an active revision are listed, and the server checks again.
5. **Limits**. Prefilled from the template, with the same bounds as the agent editor: tool calls per response from 1 to 64, per run step from 1 to 1000, and the per-response value cannot exceed the per-run-step value. Lower them if you want a tighter agent.

When you choose **Create draft agent**, the platform copies the template into your tenant as a **Draft**. The result shows:

- the draft agent, with a link that opens it in the agent editor;
- each tool the template needs and what happened to it: **Created** (a new draft tool), **Reused** (you already had a tool for that connection and operation) or **NotCreated**, with the connection it was built from;
- a checklist of the steps still to do.

## What using a template does not do

- It **never publishes** anything. A tool that was created is a draft, and it is not yet added to the agent. Tools are reused when one already exists for the same connection and operation, so using a template twice does not pile up duplicates. The usual order is: publish the tool, add it to the agent draft, check the model alias, then publish the agent. Publishing stays maker-checker: a second person publishes what the first person drafted. See [Agent Hub](/help/agent-hub).
- **Publish the tools first.** The platform remembers which tools the template meant for the agent. The agent can only use published tools, so while any of them is still a draft, **publishing the agent is refused** and the message names those tools, each as a link. The first next step in the result says the same: "Publish these tools first". Once they are published, open the agent draft: the editor adds them to the draft for you with a note, and you save to keep them. Publishing is refused again until they are in the draft, so an agent can never go live with no tools by mistake.
- It does not copy keys or secrets. Templates hold none.
- The copy is yours. Later changes to the template do not change your agent, and your changes do not change the template.

## Handling needs_review

Every template can finish with the status `needs_review` when it is unsure. The step still succeeds and nothing is routed for you. Add a **Decision** step after the agent that tests `{{nodes.<id>.output.status}}`, and send the `needs_review` branch to an approval or a person. See [Agent contracts](/help/agent-contracts#needs_review-is-wired-by-you).

## If something is refused

- **A Planned template** (the server answers with a conflict): the message names the missing engines. Nothing is created.
- **An unknown alias, limit or name:** the message says what was not accepted. Fix it and try again.
- **A connection choice:** no connection, too many, the same one twice, a connection of the wrong kind, one that is not approved or is archived, or one that does not offer a needed operation. The message says which. Nothing is created.
- **A Credential asset:** one that was not found, is not a Credential asset, or belongs to another project is refused before anything is created.
- **Not found:** the template, project or a chosen connection is gone, or you cannot reach it.
- **No permission:** you need `agents.manage`.
- **Publishing the agent is refused with tools named:** "N tools are still Draft ... publish them first" means publish those tools in Agent Hub > Tools (the links open them); "N published tools from the template are not in this draft" means add them to the agent and save, then publish.
