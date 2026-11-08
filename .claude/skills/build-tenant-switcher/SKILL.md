---
name: build-tenant-switcher
description: Tier 8 — lets a signed-in user switch between the tenants they belong to from the header, and replaces the dev sign-in's ID fields with pickers by name.
---

# Build: Tenant Switcher

## Tier & dependencies
- Tier: 8
- Depends on: `build-console-design-system`, `build-permission-enforcement`, `build-identity-access-service`
- Blocks: nothing currently planned. `build-console-sign-in` later replaces the dev sign-in page entirely.

## Source of truth
- Owner request, 2026-11-08:
  - tenants should be changeable from the header;
  - the login screen should not show IDs.
- `planning/component-technical-specification.md` §20, the acting-tenant rule, and §18 (personas)
- `tenancy.TenantUsers`, `tenancy.TenantUserRoles`

## Current state (2026-11-08)
- **Tokens:** the dev token carries `sub` and `tenant_id`, and nothing lets a user change tenant after sign-in.
- **Dev sign-in page** (`LoginPage.tsx`): two text fields with the user GUID and tenant GUID pre-filled.
- **Seed data:** one tenant ("Dev Tenant") and one user ("Dev User", Admin).

## Deliverables
- [ ] **Memberships endpoint:** `GET /api/v1/session/tenants` returns the caller's own memberships (tenant id and name, the caller's personas in each), from the validated caller only.
- [ ] **Switching:**
  - **Dev:** a dev-only endpoint issues a fresh token for a chosen tenant, but only when the caller is a member. Non-members get the same 404 as an unknown tenant. Like the dev issuer, it is registered only in Development.
  - **Seam:** the switch goes through one Console auth seam, so `build-console-sign-in` can swap it for the OIDC acting-tenant mechanism without touching the header.
- [ ] **Header tenant menu:** the tenant badge becomes a menu of the caller's tenants, marking the current one. Choosing one switches tenant, clears per-tenant client state (selected project, caches) and reloads to the Dashboard. With a single membership, it shows the name with no menu.
- [ ] **Dev sign-in by name:** a user picker showing display name and email, then that user's tenants by name, from a dev-only listing endpoint. No GUIDs are visible, and the page stays clearly labelled dev-only.
- [ ] **Dev seed data** (dev seed scripts only, never the schema migrations):
  - a second tenant;
  - named users covering each persona (Admin, Project Owner, Author, Approver, Viewer);
  - at least one user in both tenants with different personas;

  so that switching, maker-checker and permission-based hiding can be tried locally.
- [ ] **Status docs and guide:** update `docs/platform-status.md`, `docs/implementation-log.md`, and the user guide's getting-started page (if `build-user-docs` has merged).

## Definition of done
- [ ] **Membership enforced:** a real-database test proves switching to a tenant the caller is not a member of is refused, and that a switch issues a token whose tenant and permissions are the new tenant's.
- [ ] **Dev-only endpoints:** a test proves the listing and switch endpoints do not exist outside Development.
- [ ] **Console tests:** the menu lists only memberships, switching clears the project selection and reloads, the single-membership case shows no menu, and the dev sign-in shows no GUID.
- [ ] **Browser test:** sign in as a two-tenant user, switch tenant, and see a different project list and different hidden actions. Use an isolated database.
- [ ] **Builds and tests pass:** `npm run build`, the full Console suite and the Gateway tests.

## Do not
- Do not trust a client-supplied tenant without checking membership.
- Do not create a membership on switch or sign-in.
- Do not add tenant creation here.
