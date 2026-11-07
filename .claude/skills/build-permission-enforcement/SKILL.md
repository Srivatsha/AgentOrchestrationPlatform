---
name: build-permission-enforcement
description: Tier 7 — makes database personas the only authorization authority across the Gateway and Registry, closing the Registry's missing role checks.
---

# Build: Permission Enforcement

## Tier & dependencies
- Tier: 7 — highest-priority security fix; it does not need Keycloak
- Depends on: `build-run-operations`, `build-identity-access-service`, `build-web-api-gateway`, `build-workflow-registry`
- Blocks: `build-identity-provider`, `build-admin-users`, `build-audit-viewer`, `build-tenant-settings`, `build-promotion-review`, `build-agent-catalog`

## Source of truth
- `planning/component-technical-specification.md` §18, §20's permission decisions, and §23

## Scope
The Registry has no role or permission check, so any signed-in tenant user can edit, promote, roll back, delete, or manage triggers. The Gateway's four policies read a JWT role, including `Operator`, which is not a persona. Both move to `IPermissionChecker`, keeping today's dev sign-in working.

## Deliverables
- [ ] `workflows.view`, `workflows.author`, `workflows.promote`, and `runs.cancel` seeded per §§20 and 22
- [ ] A policy handler backed by `IPermissionChecker` for `CanStartRun`, `CanReadRun`, `CanCancelRun`, `CanResolveApproval`, and `CanReadConnectorCatalog`
- [ ] Permission checks on every Registry route, including triggers, versions, rollback, and delete
- [ ] Dashboard and project metrics routes require `runs.view`
- [ ] `PlatformRoles` and `Operator` removed; dev tokens carry identity only
- [ ] `GET /api/v1/session/me` returns `permissionCodes`, and Console guards and nav use them
- [ ] Registry takes author and creator only from the validated caller
- [ ] The Registry release overview (`GET /api/v1/workflows/release-overview`) requires `workflows.view`, and the Console's `useCanPromote` reads `workflows.promote` from `permissionCodes` instead of "any role except Viewer" (added 2026-11-07)
- [ ] Redaction of run input and output in Gateway responses (run detail, timeline, approval task detail), so §22's "pass through existing redaction" claim becomes true; define the redaction rule in the spec first (added 2026-11-07, flagged by run operations and the approval inbox)
- [ ] Reconcile the `runs.cancel` grant (Admin, Project Owner, Author) with the old cancel policy (Operator, Admin), which goes away with `Operator`

## Definition of done
- [ ] A real-implementation test proves a Viewer is refused on save-draft, promote, rollback, delete, and trigger changes
- [ ] A persona change takes effect on the next request, without a new token
- [ ] Maker-checker still applies to a permitted promoter
- [ ] A test covers every Registry and Gateway route against an allowed and a refused persona
- [ ] Grep finds no `RequireClaim("role"` in the Gateway
- [ ] Full backend and Console test suites pass

## Do not
- Do not authorize anything from a token role claim
- Do not add Keycloak or OIDC here
- Do not remove the dev issuer yet; `build-console-sign-in` does that
