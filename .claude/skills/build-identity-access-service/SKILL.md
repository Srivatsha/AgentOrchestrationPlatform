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
- `planning/component-technical-specification.md` §18 — `IPermissionChecker`, `IPersonaCatalog`, `IPersonaAssignmentService`, including the **2026-10-02 correction** in the Responsibility section — read it before starting, it replaces the originally-drafted persona names with the real, already-live ones
- `planning/component-technical-specification.md` §12 — the Multi-Tenancy library this extends; read its "Known limitation" note on `TenantId` chains before touching anything here
- `planning/data-model-specification.md` §4.1 — `tenancy.Permissions`, `tenancy.RolePermissions`, the corrected persona-seed paragraph
- `src/ApprovalsHitl/AgentPlatform.ApprovalsHitl.Application/Options/ApprovalsHitlOptions.cs` — confirm for yourself that `OverrideRoleName`/`EscalationRoleName` both default to the literal string `"Admin"` before touching anything in `tenancy.Roles`

## Scope
Own the new `tenancy.Permissions`/`tenancy.RolePermissions` tables; extend (never replace)
`tenancy.Roles`/`tenancy.TenantUserRoles`, which already ships four live seeded rows from Tier 1's
`0002_Tenancy.sql` — `Viewer`, `Author`, `Approver`, `Admin` — with real assignments against them
(45 `Admin`, 13 `Approver` at last check) under a live `UQ_Roles_Name` constraint. **This chunk
reuses those four names exactly as-is and adds exactly one new row, `Project Owner`** — it does
**not** insert a competing `Administrator`/`Developer` pair. `RolePermissions` rows attach to the
four existing `RoleId`s (looked up by `Name`, never re-inserted or renamed); only `Project Owner`
is a plain `INSERT`. This reconciliation is zero-blast-radius: no existing role changes identity,
and `build-approvals-hitl`'s `"Admin"`-keyed defaults keep resolving correctly. The
**last-Administrator guard keys on the literal role name `Admin`**, not an invented string.

**This chunk is the platform's single authorization seam going forward.** Every other service's
`*.Api` project is expected to evaluate permission checks through `IPermissionChecker` rather than
its own ad hoc role list — this is the first thing the mandatory security reviewer checks on every
*other* Tier 4/4.5/5 chunk's review from this point on.

## Deliverables
- [ ] `IPermissionChecker.HasPermissionAsync` — never throws for an unknown user/code/tenant; returns `false` uniformly, cacheable per `(tenantId, userId)` for a single request's lifetime only (never cross-request)
- [ ] `IPersonaCatalog.ListPersonasAsync` — read-only, lists each of the five personas (`Admin`, `Project Owner`, `Author`, `Approver`, `Viewer`) with its full granted-permission set
- [ ] `IPersonaAssignmentService` — `AssignAsync`/`RevokeAsync` are additive (a user may hold more than one persona); both themselves require the caller to hold `personas.manage`, checked through `IPermissionChecker` itself
- [ ] **Last-Admin guard**: `RevokeAsync` rejects revoking a tenant's sole remaining assignment of the role literally named `Admin` from any user — an explicit, tested guard, not an accident of the generic revoke path
- [ ] New migration script: `tenancy.Permissions`, `tenancy.RolePermissions`, `RolePermissions` rows attaching to the four **existing** `Admin`/`Author`/`Approver`/`Viewer` `RoleId`s (looked up by `Name`) plus one new `INSERT` for `Project Owner`, with permission-code grants (`runs.view`, `runs.start`, `approvals.resolve`, `projects.manage`, `queues.manage`, `assets.manage`, `personas.manage`, extendable by later chunks without a code change here) — `Admin` gets every code; `Project Owner` gets everything except `personas.manage`; `Author` gets `runs.view`/`runs.start`/`queues.manage`/`assets.manage`; `Approver` gets `runs.view`/`approvals.resolve`; `Viewer` gets `runs.view` only

## Definition of done
- [ ] Every persona's exact permission set is asserted explicitly in a test — a regression silently dropping a permission from a persona fails a test, not ships unnoticed
- [ ] A test confirms the four existing `RoleId`s are unchanged (same ids as before this migration) and that exactly one new row (`Project Owner`) was inserted — not four renames plus one insert
- [ ] Last-Admin guard tested directly: revoking the sole `Admin`-persona assignment in a tenant is rejected with a named exception; revoking one of two is allowed
- [ ] A test confirms `build-approvals-hitl`'s existing `"Admin"`-keyed `OverrideRoleName`/`EscalationRoleName` defaults still resolve correctly against `tenancy.Roles` after this chunk's migration runs
- [ ] `IPermissionChecker` tested against the real `tenancy.RolePermissions` table via the real implementation, not only a fake substituted in test setup (architect.md 6a) — this interface is the platform's new authorization seam, so this is exactly the check that mattered when `EfPromotionPolicyProvider` shipped broken
- [ ] `AssignAsync`/`RevokeAsync` reject an unauthorized caller server-side, proven with a real unauthorized-caller test

## Do not
- Do not modify `build-multitenancy-library`'s original `tenancy.Roles`/`tenancy.TenantUserRoles` migration script — add new scripts only
- Do not rename the existing `Admin`, `Author`, `Approver`, or `Viewer` rows, and do not insert competing rows with different names for the same concept (no `Administrator`, no `Developer`) — reuse the four live names exactly as they are
- Do not let `IPermissionChecker`'s per-request cache leak across requests or across users — a stale cached `true` for a just-revoked permission is a real authorization bug, not a performance nitpick
- Do not implement persona assignment as a single-slot "set the role" operation — `tenancy.TenantUserRoles` already supports multiple roles per user and this chunk must not narrow that
