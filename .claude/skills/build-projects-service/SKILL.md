---
name: build-projects-service
description: Tier 4 — the grouping context (UiPath's "Folder" equivalent) that workflows, queues, and assets scope to.
---

# Build: Projects Service

## Tier & dependencies
- Tier: 4 (parallel with other Tier 4 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library`
- Blocks: `build-queues-service` and `build-assets-service` only in the sense that they add a
  `ProjectId` FK to `projects.Projects` (code against the table shape below, don't wait on this
  chunk's own `Approved` verdict to do that); `build-platform-dashboard`, `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §15 — `IProjectReader`, `IProjectService`, `IProjectMembershipService`
- `planning/data-model-specification.md` §4.1 — `projects.Projects`, `projects.ProjectMembers`, the additive `registry.WorkflowDefinitions.ProjectId` column

## Scope
Own `projects.Projects` and `projects.ProjectMembers`. Add the additive, nullable
`registry.WorkflowDefinitions.ProjectId` migration — this is the one place this chunk's migration
touches a table it doesn't own; it's an `ALTER TABLE ... ADD` only, never a rewrite of
`build-data-model-migrations`'s original script, and that chunk's `Approved` verdict is not
reopened by this addition. This chunk depends on `IPermissionChecker` (`build-identity-access-service`,
also Tier 4) for its own write-authorization checks — code against that interface's signature now;
don't block starting on that sibling chunk's own completion.

## Deliverables
- [ ] `IProjectReader.FindAsync` — cross-tenant project ids resolve identically to "not found" as a genuinely-nonexistent id (see interface remarks in spec §15); never a distinguishable 403
- [ ] `IProjectService.CreateAsync`/`ArchiveAsync` — archiving is soft; no code path hard-deletes a `Projects` row or cascades to anything referencing it
- [ ] `IProjectMembershipService` — add/remove/list members, each member's grant is an existing `tenancy.Roles` id (persona), not a project-local role of its own
- [ ] New migration script(s): `projects.Projects`, `projects.ProjectMembers`, the additive `WorkflowDefinitions.ProjectId` column, `ref.ProjectStatusCodes` seed

## Definition of done
- [ ] Isolation test: tenant A's `FindAsync` on tenant B's real project id returns null, not an exception or a distinguishable error
- [ ] Archiving a project leaves every workflow/queue/asset row referencing it untouched and still queryable
- [ ] Membership writes (`AddMemberAsync`/`RemoveMemberAsync`) call through `IPermissionChecker` for `projects.manage` and are rejected server-side when absent — proven with a real unauthorized-caller test, not just a passing happy path
- [ ] Running the full migration script set against a database already at the Tier 3 baseline is idempotent (re-run logs "no new scripts" on the second pass) — same proof `build-data-model-migrations` already gave, extended to the new scripts

## Do not
- Do not modify or re-run `build-data-model-migrations`'s original script files — add new ones only
- Do not implement a project-local role system — membership grants reference `tenancy.Roles` (personas), the single source of truth `build-identity-access-service` owns
- Do not expose a hard-delete for projects anywhere, including an "admin override" — archive is the only lifecycle transition past Active
