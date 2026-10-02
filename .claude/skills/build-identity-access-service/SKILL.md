---
name: build-identity-access-service
description: Tier 4 — the one source of truth for "can this user do this, in this tenant"; extends the existing tenancy.Roles table into named, permission-bearing personas.
---

# Build: Identity & Access Service (Personas / RBAC)

## Tier & dependencies
- Tier: 4 (parallel with other Tier 4 chunks)
- Depends on: `build-data-model-migrations`, `build-multitenancy-library` (owns `tenancy.Roles`/`tenancy.TenantUserRoles`, which this chunk extends, not replaces)
- Blocks: `build-projects-service`, `build-queues-service`, `build-assets-service`, and every
  other `*.Api` project's own authorization checks (code against `IPermissionChecker`'s signature
  now; a revision item is logged against any chunk still found checking roles its own way once
  this ships), `build-platform-dashboard`, `build-console-orchestrator-modules`

## Source of truth
- `planning/component-technical-specification.md` §18 — `IPermissionChecker`, `IPersonaCatalog`, `IPersonaAssignmentService`
- `planning/component-technical-specification.md` §12 — the Multi-Tenancy library this extends; read its "Known limitation" note on `TenantId` chains before touching anything here
- `planning/data-model-specification.md` §4.1 — `tenancy.Permissions`, `tenancy.RolePermissions`, the seeded default personas

## Scope
Own the new `tenancy.Permissions`/`tenancy.RolePermissions` tables; extend (never replace)
`tenancy.Roles`/`tenancy.TenantUserRoles`, which `build-multitenancy-library` already owns and
shipped `Approved` in Tier 1 — this is additive schema, not a reopening of that chunk's verdict.
**This chunk is the platform's single authorization seam going forward.** Every other service's
`*.Api` project is expected to evaluate permission checks through `IPermissionChecker` rather than
its own ad hoc role list — this is the first thing the mandatory security reviewer checks on every
*other* Tier 4/4.5/5 chunk's review from this point on.

## Deliverables
- [ ] `IPermissionChecker.HasPermissionAsync` — never throws for an unknown user/code/tenant; returns `false` uniformly, cacheable per `(tenantId, userId)` for a single request's lifetime only (never cross-request)
- [ ] `IPersonaCatalog.ListPersonasAsync` — read-only, lists each persona with its full granted-permission set
- [ ] `IPersonaAssignmentService` — `AssignAsync`/`RevokeAsync` are additive (a user may hold more than one persona); both themselves require the caller to hold `personas.manage`, checked through `IPermissionChecker` itself
- [ ] **Last-Administrator guard**: `RevokeAsync` rejects revoking a tenant's sole remaining Administrator persona from any user — an explicit, tested guard, not an accident of the generic revoke path
- [ ] New migration script: `tenancy.Permissions`, `tenancy.RolePermissions`, seeded default personas (Administrator, Project Owner, Developer, Approver, Viewer) with their permission-code grants (`runs.view`, `runs.start`, `approvals.resolve`, `projects.manage`, `queues.manage`, `assets.manage`, `personas.manage`, extendable by later chunks without a code change here)

## Definition of done
- [ ] Every seeded persona's exact permission set is asserted explicitly in a test — a regression silently dropping a permission from a persona fails a test, not ships unnoticed
- [ ] Last-Administrator guard tested directly: revoking the sole Administrator in a tenant is rejected with a named exception; revoking one of two Administrators is allowed
- [ ] `IPermissionChecker` tested against the real `tenancy.RolePermissions` table via the real implementation, not only a fake substituted in test setup (architect.md 6a) — this interface is the platform's new authorization seam, so this is exactly the check that mattered when `EfPromotionPolicyProvider` shipped broken
- [ ] `AssignAsync`/`RevokeAsync` reject an unauthorized caller server-side, proven with a real unauthorized-caller test

## Do not
- Do not modify `build-multitenancy-library`'s original `tenancy.Roles`/`tenancy.TenantUserRoles` migration script — add new scripts only
- Do not let `IPermissionChecker`'s per-request cache leak across requests or across users — a stale cached `true` for a just-revoked permission is a real authorization bug, not a performance nitpick
- Do not implement persona assignment as a single-slot "set the role" operation — `tenancy.TenantUserRoles` already supports multiple roles per user and this chunk must not narrow that
