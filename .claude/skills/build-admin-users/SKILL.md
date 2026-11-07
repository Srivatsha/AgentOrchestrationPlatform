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

## Deliverables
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
