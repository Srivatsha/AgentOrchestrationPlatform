---
name: build-admin-users
description: Tier 9 — real user administration: a user directory, assigning personas by name, seeing who holds what, project members, and archived projects.
---

# Build: Admin Users

## Tier & dependencies
- Tier: 9
- Depends on: `build-permission-enforcement`, `build-identity-access-service`, `build-projects-service`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§15, 18, and 23

## Current state (checked by the coordinator on master `f21d4ad`, 2026-11-12)
- **Membership data exists:** `projects.ProjectMembers` with `ProjectsService.Application` `IProjectMembershipService`/`ProjectMembershipService`, `IProjectMemberStore`, `ProjectMember`; Gateway project member endpoints exist. Nothing enforces membership on workflows, runs, chat, queues, assets or usage today; any tenant member with the persona permission can act on any project.
- **Who has Admin:** tenant-wide decisions use `personas.manage` (Admin) through `IPermissionChecker`; `build-llm-provider-settings` (merged `6c77e95`) already limits Project Owners to projects they own through `projects.ProjectMembers`. Reuse that check; don't write a second one.
- **Route families to gate:** Registry workflows and versions, release and promotion, triggers (Registry API); runs, step details, timeline, approvals inbox, Studio chat and layouts, queues, assets, project metrics, `/api/v1/usage`, project provider keys (Web API Gateway). Lists filter to the caller's projects; single-item reads return the same 404 as missing.
- **Runs started by triggers** have no user; the trigger identity is checked against the workflow's project, not a person.
- **Name-only directory:** `GET .../workflow-studio/directory/members` (`WorkflowStudioCollaborationController`) returns names only; the new admin user list is separate and Admin-only.
- **Parallel chunk:** `build-agent-tool-calling` (C:\wt\tools) edits the LLM Gateway, Runner, Agent Catalog and the Console permission matrix (`agents.view`). Expect a small conflict in `permissionMatrix.ts`; merge master before your final review.
- **Suggested phases:** A) membership enforcement on the server with the data migration (every current tenant member becomes a member of every existing project), B) Console filtering and the admin screens. Security review covers phase A before phase B starts.

## Owner decision, 2026-11-12: project access follows per-user membership
Today any Author in a tenant can run or chat against any project's workflow, which spends that project's LLM provider key (`build-llm-provider-settings`). The owner wants access per user per project: a user can view, run, author or chat in a project only when they are a member of it (`projects.ProjectMembers`), or a tenant Admin. Enforce it on the server for workflows, runs, Studio chat, queues, assets and usage; personas still decide what a member may do inside the project. Include a migration plan for existing data (for example, make current tenant members members of every existing project, so nothing breaks on the day it ships), tests for every route family, and the Console filtering.

## Deliverables
- [ ] **Project membership enforced per user** (owner decision above).
- [ ] Admin-only user list API for the tenant, with personas, separate from the name-only `directory/members` route
- [ ] Users page with search
- [ ] Assign and revoke personas by choosing a user and persona, replacing the pasted GUID
- [ ] Personas page shows who holds each persona
- [ ] Project members screen using the existing endpoints
- [ ] View and restore archived projects
- [ ] Hide Admin navigation from users without permission

## Definition of done
- [ ] A permission test covers every new route, and the user list exposes email only to permitted callers
- [ ] The last-Admin guard shows a clear error
- [ ] A 403 appears as an error state, never a false success
- [ ] Component tests mock client interfaces; full test suites pass

## Do not
- Do not compute authorization on the client beyond hiding controls
- Do not expose users from another tenant
- Do not build invitations here; they arrive through `build-identity-provider`
