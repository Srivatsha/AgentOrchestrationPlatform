---
name: build-agent-hub-assistant
description: Tier 10 — an AI assistant chat in Agent Hub (like Workflow Studio's) that explains what is available (connectors, operations, node types, agents, tools, prompts) and proposes tool and agent drafts for the developer to review; it never publishes.
---

# Build: Agent Hub Assistant

## Tier & dependencies
- Tier: 10
- Security depth: **threat note** (prompt injection through catalog text such as tool and MCP descriptions, visibility limited to what the user can see, model spend on the right key).
- Depends on:
  - `build-agent-sharing`: tenant and project scope; the Scope filter replaces the global dropdown;
  - `build-connector-operations-catalog`;
  - `build-agent-contracts`, so the assistant can propose input and output schemas;
  - the Studio assistant (`WorkflowStudioChatController`, `WorkflowStudioChatSessionsController`, Console `src/studio/components/Chat*`).
- Run by the **Frontend Architect**. Builders: **Backend Dev**, **UI Dev**. **Security Engineer**, **QA Engineer**. At most two revision cycles.

## Source of truth: owner request, 2026-11-15
"Have a chat box similar to Studio in Agent Hub for developers and admins to create tools and get information about what is available before building."

## Deliverables
1. **Assistant panel in Agent Hub,** the same look and behaviour as the Studio AI Assistant: sessions, history and a session picker. It is available on the Agents, Tools, Connectors and Node types tabs and in the editors.
2. **Answers about what's available,** grounded in the catalog the user can actually see:
   - connectors and their operations (Available or Planned, inputs and outputs, risk);
   - node types;
   - agents, tools and prompt versions in scope (tenant level plus the user's projects);
   - where each is used.

   Every answer that names an item links to it. Read-only tools give the model this data; it never sees credentials, secret values or other tenants' data, and project-level items from projects the user isn't a member of are invisible.
3. **Drafts it can propose** (shown as a reviewable diff, applied only when the user clicks Apply, always as a **Draft**):
   - a new tool from an Available connector operation (name, description, input schema from the operation, side effect, credential scope name; never a secret);
   - a new agent (instructions, model alias, chosen tools, limits, and an input and output contract when `build-agent-contracts` is present);
   - edits to an existing draft.

   It never publishes, archives or promotes: those stay with people and maker-checker. A proposal on a Planned operation is refused with an explanation.
4. **Model calls** go through the LLM Gateway:
   - the key is the selected scope's: the project's key for a project, the tenant default key for Tenant;
   - usage is recorded with user and project (or tenant);
   - the same caps and limits as the Studio assistant.
5. **Untrusted text:** catalog descriptions (especially MCP-synced tool descriptions) are passed as data, never as instructions; tested with injection fixtures.
6. Help page "Ask the Agent Hub assistant".

## Definition of done
- Tests:
  - visibility (can't see or propose items from non-member projects or other tenants);
  - proposals are created only as Drafts and only on Apply;
  - Planned operations refused;
  - no secrets in prompts or proposals;
  - injection fixtures (a hostile tool description can't make it publish, reveal data or change scope);
  - usage recorded on the right key;
  - Console tests for the panel, diffs and Apply.
- Full suites pass; Security Engineer threat note and sign-off; QA review.

## Do not
- Do not let the assistant publish, archive, promote or change scope.
- Do not give the model credentials, secret values or data the user can't see.
- Do not treat catalog text as instructions.

## Isolation
- Branch `feat/agent-hub-assistant`, worktree `C:\wt\hubai`, database `AgentPlatformHubAi`, ports 74xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`. Specialists in the foreground. Status docs not edited on the branch.
