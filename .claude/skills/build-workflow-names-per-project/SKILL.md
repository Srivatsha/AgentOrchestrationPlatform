---
name: build-workflow-names-per-project
description: Tier 10 — workflow names become unique inside a project instead of across the tenant (owner decision), which removes the name-existence leak across projects; project names stay unique per tenant.
---

# Build: Workflow Names Unique per Project

## Tier & dependencies
- Tier: 10
- Security depth: **threat note** (removes a cross-project existence oracle; any name-based lookup must not become ambiguous).
- Depends on: `build-membership-hardening` (generic `name_not_available` 409, merge first)
- Run by the **Backend Architect**. Builders: **Data Dev**, **Backend Dev**, **UI Dev** if Console text changes. **Security Engineer**, **QA Engineer**. At most two revision cycles.

## Source of truth: owner decision, 2026-11-15
"Workflow names should be unique inside the projects, not at the tenant level." Raised by the `build-membership-hardening` review: with tenant-wide uniqueness, even a generic "not available" error reveals that some workflow in a hidden project uses the name.

## Deliverables
1. **Migration** (next free number):
   - drop the tenant-wide unique constraint or index on workflow names (`registry.WorkflowDefinitions`; confirm the exact name in the migrations);
   - add uniqueness on (TenantId, ProjectId, Name) for workflows in a project, plus a filtered unique index on (TenantId, Name) where ProjectId IS NULL, so workflows without a project stay unique among themselves;
   - project names stay unique per tenant (`UQ_Projects_Tenant_Name`, unchanged).

   No data change is needed: going from tenant-wide to per-project uniqueness can't create duplicates. Still, verify the migration is idempotent and reversible in a test.
2. **Name-based lookups:** find every place a workflow is found **by name** (Registry and Gateway services, triggers, call-workflow nodes, promotion, Studio, Console search, tests, seed data). Change each to use the id, or a name plus project scope, so two projects with the same workflow name can never resolve to the wrong one. List every site in the report.
3. **Errors:**
   - create and rename collisions now happen only inside the caller's project (or among workflows with no project);
   - the response stays the generic 409 `name_not_available`;
   - the same name in a different project is allowed;
   - the help text says so.
4. **Console:** where a workflow is shown across projects ("All projects" lists, Runs, Environments, Approvals), show the project next to the workflow name so duplicates are distinguishable.

## Definition of done
- Real-database tests:
  - the same name allowed in two projects;
  - a collision refused inside one project, and among workflows with no project;
  - rename rules;
  - each name-based lookup is unambiguous with duplicates present;
  - promotion and triggers work with duplicate names across projects;
  - the oracle is gone (a hidden project's names don't affect another project's create).
- Full Registry, Gateway, PlatformApi and Console suites pass; Security Engineer threat note and sign-off; QA review.

## Isolation
- Branch `feat/workflow-names`, worktree `C:\wt\wfnames`, database `AgentPlatformWfNames`, ports 75xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`. Specialists in the foreground. Status docs not edited on the branch.
