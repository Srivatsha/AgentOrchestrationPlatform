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
- [ ] `IProjectService.CreateAsync`/`ArchiveAsync` — archiving is soft; no code path hard-deletes a `Projects` row or cascades to anything referencing it; **both methods require `projects.manage` via `IPermissionChecker`, checked at this layer, not deferred to the hosting `*.Api` project** (corrected 2026-10-02, escalation E1 — §15's contract remarks now state this explicitly)
- [ ] `IProjectMembershipService` — add/remove/list members, each member's grant is an existing `tenancy.Roles` id (persona), not a project-local role of its own
- [ ] New migration script(s): `projects.Projects`, `projects.ProjectMembers` (**with its own `TenantId` column, FK'd as a composite `(TenantId, UserId)` against `tenancy.TenantUsers(TenantId, UserId)` — not a bare FK to the global `tenancy.Users`**, corrected 2026-10-02, escalation E2), the additive `WorkflowDefinitions.ProjectId` column, `ref.ProjectStatusCodes` seed

## Definition of done
- [ ] Isolation test: tenant A's `FindAsync` on tenant B's real project id returns null, not an exception or a distinguishable error
- [ ] Archiving a project leaves every workflow/queue/asset row referencing it untouched and still queryable
- [ ] A real unauthorized-caller test confirms `CreateAsync` and `ArchiveAsync` are each rejected server-side when the caller lacks `projects.manage` — not just `IProjectMembershipService`'s writes
- [ ] Membership writes (`AddMemberAsync`/`RemoveMemberAsync`) call through `IPermissionChecker` for `projects.manage` and are rejected server-side when absent — proven with a real unauthorized-caller test, not just a passing happy path
- [ ] A real test confirms `AddMemberAsync` rejects a `userId` that exists in `tenancy.Users` but has no `tenancy.TenantUsers` row for the project's own tenant — the FK makes this impossible to insert; the test should confirm the store surfaces this as a real, named failure rather than an unhandled `SqlException`
- [ ] `EfProjectMemberStore`'s own write (`UpsertAsync`/equivalent) is itself tenant-scoped — it additionally verifies the target `ProjectId` belongs to the caller's tenant before writing, since the FK alone can confirm "this user belongs to *some* tenant that matches" but not "this project belongs to that same tenant" (revision item R5)
- [ ] **architect.md 6a**: the real `EfProjectStore.InsertAsync` (or equivalent) is exercised by at least one real-database integration test — not only `FakeProjectStore` in every test (revision item R1)
- [ ] Running the full migration script set against a database already at the Tier 3 baseline is idempotent (re-run logs "no new scripts" on the second pass) — same proof `build-data-model-migrations` already gave, extended to the new scripts

## Do not
- Do not modify or re-run `build-data-model-migrations`'s original script files — add new ones only
- Do not implement a project-local role system — membership grants reference `tenancy.Roles` (personas), the single source of truth `build-identity-access-service` owns
- Do not expose a hard-delete for projects anywhere, including an "admin override" — archive is the only lifecycle transition past Active
- Do not leave `CreateAsync`/`ArchiveAsync` ungated on the theory that the hosting `*.Api` layer will check — this library enforces its own authorization, like every other Tier 4 write surface
