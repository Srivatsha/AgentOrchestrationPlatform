---
name: build-agent-sharing
description: Tier 10 — agents and tools have a scope, Tenant (generic, usable by every project) or Project (that project only), with Promote to Tenant; Agent Hub drops the global project dropdown for a Scope filter; and an agent always runs with the credentials, assets and model key of the project that runs it.
---

# Build: Agent and Tool Scope (Tenant or Project)

## Tier & dependencies
- Tier: 10
- Security depth: **full threat model** (credential and key scope across projects, who can publish for the whole tenant).
- Depends on: `build-admin-users`, `build-agent-tool-calling`, `build-agent-catalog`, `build-agent-invoke`, `build-library-console` (Agent Hub), `build-connector-operations-catalog`
- Run by the **Security Architect** (it changes authorization and credential scope). Builders: **Data Dev**, **Backend Dev**, **UI Dev**. **Security Engineer**, **QA Engineer**. At most two revision cycles.

## Source of truth: owner decisions
**2026-11-13 (still in force):** resolution always happens in the **running** project. Credentials, assets, bindings and the LLM provider key for an agent step resolve in the project of the run that pinned the agent, never the agent's owning project. Each run step records both the agent's scope and the run's project.

**2026-11-15 (replaces the earlier opt-in "sharing setting"):**
- Generic agents and tools live at **tenant level** and are reused by every project. Project-specific ones live at **project level**. **Scope is the sharing:** there is no separate sharing flag.
- **Tenant-level items:** **tenant Admins and Project Owners** (the project admin persona) may create, edit and publish them. Publish stays maker-checker (a second person).
- **Promote to Tenant:** an item at project level can be promoted to tenant level by someone allowed to publish at tenant level. It becomes a new tenant-level version; the project-level original is unchanged or archived (the author chooses).
- **Agent Hub has no global Projects dropdown.** Agents and Tools lists get a **Scope** filter: Tenant, each project the user is a member of, and All I can see.

## Current state (master; verify at pre-start)
- `agents.Agents.ProjectId` and `agents.Tools.ProjectId` are nullable (migration 0033). NULL means tenant-wide. The data model already fits; the rules and screens don't.
- Catalog routes check `agents.*`/`tools.*` personas only, not membership or scope. Cross-project pins are allowed (§21).
- `IProjectAccessPolicy` (ProjectsService) is the single membership check; don't write a second one.
- Agent Hub is `scoped: true` in `frontend/console/src/components/navConfig.tsx`, so it follows the global project selection.

## Deliverables
1. **Scope rules on the server:**
   - **Tenant-level items:** visible to every tenant user with `agents.view`; pinnable from any project. Create, edit and publish need tenant Admin or Project Owner (of any project), plus the existing `agents.*`/`tools.*` persona.
   - **Project-level items:** visible and pinnable only by that project's members and tenant Admins (same 404 for others). Create, edit and publish follow the existing personas within that project.
   - **Checks at:** draft save, publish, pin (workflow save and promotion), and run start (replay-safe).
2. **Promote to Tenant:** `POST /api/v1/agents/{id}/promote-to-tenant` and the same for tools.
   - Copies the chosen published version into a new tenant-level item as a Draft.
   - It is then published by maker-checker. The original stays, or is archived.
   - Tool pins inside a promoted agent must point to tenant-level tools, or the promotion is refused with a list.
   - Audited.
3. **Run in the running project (rule 1):**
   - credential leases, asset bindings and the LLM key for `agent.invoke` steps use the run's project;
   - tested for a tenant-level agent run from two different projects.
4. **Agent Hub:**
   - remove the global project scope (`scoped: false` for Agent Hub);
   - add the Scope filter (Tenant, my projects, All I can see) held in the URL;
   - a scope badge on each row;
   - creating an item asks for the scope;
   - a "Promote to Tenant" action, shown only to allowed users;
   - the Studio agent picker shows tenant-level items plus the workflow's own project's items.
5. **Run step records** the agent's scope and the run's project; the step drawer shows "Agent from: Tenant" or "Agent from project X".
6. **Migration:** existing project-level items stay project-level. Existing cross-project pins (agent in project A pinned by a workflow in project B) are listed. They are not broken: the report proposes promoting them to tenant level, and the owner decides.
7. Spec §21 amended; help pages for scope and promotion.

## Definition of done
- **Real-database tests:**
  - a project B member cannot read, pin or run project A's project-level agent;
  - a tenant-level agent runs from projects A and B, each with its own credentials and key;
  - only Admins and Project Owners can create, publish or promote at tenant level;
  - maker-checker holds for tenant-level publish;
  - promote refuses project-level tool pins;
  - each catalog route family respects scope.
- A replay test for the run-start check.
- Full suites pass. Security Architect sign-off; QA review.

## Do not
- Do not resolve credentials, assets or keys from the agent's owning project.
- Do not reintroduce a separate sharing flag.
- Do not break existing pins silently.

## Isolation
- Branch `feat/agent-scope`, worktree `C:\wt\scope`, database `AgentPlatformScope`, ports 90xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`. Specialists in the foreground, one at a time. Status docs not edited on the branch.
