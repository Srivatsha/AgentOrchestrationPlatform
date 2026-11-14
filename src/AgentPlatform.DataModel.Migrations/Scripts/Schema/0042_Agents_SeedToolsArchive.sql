-- File: 0042_Agents_SeedToolsArchive.sql
-- build-library-console (Tier 10), component-technical-specification.md section 21 Decisions (owner, 2026-11-13).
-- Additive and idempotent: seeds the tools.archive permission and attaches it to exactly Admin (owner decision, 2026-11-14: Admin persona only),
-- joined by role name and permission code, never by hardcoded GUID. Archiving a tool and the new unarchive
-- no longer need tools.manage; Author keeps tools.manage (create and edit) but cannot archive or unarchive; Project Owner does not hold it either.
-- Personas are global rows in tenancy.Roles (not per tenant), so existing and future tenants are covered by this one seed.

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('tools.archive')) AS v(Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE p.Code = 'tools.archive' AND r.Name = 'Admin'
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
