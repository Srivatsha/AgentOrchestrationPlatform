---
name: build-capability-catalog-and-assistant
description: Tier 10 — one capability catalog answering "what can this project or workflow use?" (agents with contracts, tools, connector operations, node types, assets by name and type, queues), shared by the Studio palette and pickers, and one platform assistant (the Studio assistant extended to Agent Hub) that explains it and proposes drafts but never publishes. Agent descriptors are shaped for a later A2A Agent Card export.
---

# Build: Capability Catalog and Platform Assistant

## Tier & dependencies
- Tier: 10
- Security depth: **threat note** (visibility by scope and membership, no secret values in the catalog or prompts, prompt injection through catalog text, model spend on the right key).
- Depends on:
  - `build-agent-sharing`: tenant and project scope, plus the Scope filter;
  - `build-starter-agents`, so the catalog has real content;
  - `build-agent-contracts`: input and output schemas;
  - `build-connector-operations-catalog`;
  - the existing Studio assistant (`WorkflowStudioChatController`, `WorkflowStudioChatSessionsController`, Console `src/features/studio/components/Chat*`).
- Run by the **Backend Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer**, **QA Engineer**. At most two revision cycles.

## Source of truth: owner decisions, 2026-11-15
- A separate Agent Hub assistant was debated and judged premature and duplicative. Instead: **one capability catalog plus one platform assistant**, extending the Studio assistant, used in **Studio and Agent Hub**.
- Business users building a workflow need to know what agents, tools, connectors, node types, **assets and queues** that project and workflow can use.
- **A2A (Agent2Agent) is not built now.** Agent descriptors in the catalog are shaped so an A2A Agent Card export later is a mapping, not a redesign. A2A interop (exposing agents, calling external agents) is a later owner discussion, "when the system matures", after `build-network-boundaries`.

## Deliverables
1. **Capability catalog API** (read-only, user principal): `GET /api/v1/capabilities?projectId=&workflowId=&kind=&search=` returns what the caller may use in that context, filtered by tenant, scope (tenant level plus the project's own) and membership:

   | Kind | What each entry includes |
   |---|---|
   | Agents | name, description, scope, the pinned and published versions, the **contract** (input and output schema, as "skills"), model alias, tools used |
   | Tools | name, connector operation, side effect, credential scope **name** |
   | Connector operations | Available or Planned, inputs and outputs, risk |
   | Node types | from the server descriptor catalog |
   | Assets | name, type and scope only. **Never a value:** credential assets show only their scope name, and secret text is never included |
   | Queues | name, scope, and the item schema where defined |

   Each entry has a stable id and a link target. The agent entry's fields are named and documented so they map one-to-one onto an A2A Agent Card (name, description, skills, input and output modes); write that mapping in the help page for developers.
2. **One source for people and the assistant:** the Studio palette, the agent, tool, asset and queue pickers, and Agent Hub lists read the same catalog, so what a person sees and what the assistant sees can never differ.
3. **Platform assistant:** the Studio assistant extended to Agent Hub.
   - **Same behaviour as today's:** sessions, history, limits.
   - **Knows its context:** the page, plus the workflow and its project in Studio, or the scope in Agent Hub.
   - **Read-only catalog tools:** answers "what can I use here?" with links.
   - **Proposals, shown as a reviewable diff and applied only on the user's click:** in **Studio**, workflow steps and bindings (as today); in **Agent Hub**, agent drafts (instructions, tools, limits, contract).
   - **Never** publishes, archives, promotes, changes scope or reads asset values.
   - **Model calls:** through the LLM Gateway on the context's key (project key, or the tenant default for Tenant scope), with usage recorded.
4. **Untrusted text:** catalog descriptions (especially MCP-synced ones) are data, never instructions, with injection fixtures.
5. Help pages: the capability catalog, the assistant in Studio and Agent Hub, and the A2A field mapping note.

## Definition of done
- **Tests:**
  - catalog visibility by scope and membership (non-member project items absent, other tenants absent);
  - assets never return values;
  - the palette and pickers match the catalog;
  - assistant proposals only on Apply and only as drafts or diffs;
  - injection fixtures;
  - usage on the right key;
  - Console tests for the assistant in both places.
- Full suites pass; Security Engineer threat note and sign-off; QA review.

## Do not
- Do not build A2A endpoints or an A2A client (later owner discussion).
- Do not build a second, separate assistant.
- Do not expose asset or credential values to the catalog, the model or the assistant.


## Parked into this chunk (owner, 2026-11-18)
- **Studio assistant sees project assets.** Studio's Assets and Queues tabs were removed (`b9d93d63`) on the understanding that the assistant discovers them. Today it cannot: asked about an asset binding, it asks the author for the exact name. Give the Studio assistant the selected project's and tenant's asset names and types (and queue names) from the catalog, never values, so it can propose `{{assets.<Name>}}` bindings itself. Covered by a test where the assistant proposes a binding to an existing asset by name.

## Owner decisions, 2026-11-28: assistant speed-up and prompt library
Evidence: on the step 13 side-port run, the Studio assistant built an "Add to work queue" chain but asked the owner to paste the queue's id, which no screen shows. It sees only the graph.
- **Part 1 (step 17, before the demo) adds one narrow item:** the Studio assistant receives the selected project's capabilities by name (work queues, agents, tools, approved connections, asset names and types, never values). When it proposes a step whose setting is an id picked by name (queue, agent version, tool version, connection), it names the item and the Console resolves the name to the id within that project, or refuses with a plain message. The model never invents or receives cross-project ids. Test: the assistant builds Add to work queue with the project's queue chosen by name.
- **Part 2 (step 19, after the demo) absorbs `build-prompt-library` for the assistant:**
  - a new prompt kind, "Studio assistant", using the prompt library's versioning and second-person publish;
  - the assistant's own instructions become platform-operator data (no hardcoded prompt text);
  - a tenant layer is added on top, published by a second person and recorded per session;
  - starter prompts appear as one-click buttons in the assistant panel and open a process blueprint (step 18.5) where one fits.
  - No separate "assistant prompt library".

## Isolation
- Branch `feat/capability-catalog`, worktree `C:\wt\capcat`, database `AgentPlatformOwnerTest` only (never create a database), side ports per `CLAUDE.md`. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`. Specialists in the foreground. Status docs not edited on the branch.
