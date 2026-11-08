-- File: 0034_Agents_SeedToolsPublish.sql
-- build-agent-catalog-hardening (Tier 10), component-technical-specification.md section 21 Decisions.
-- Additive and idempotent: seeds the tools.publish permission and attaches it to Admin, Project Owner
-- and Approver, joined by role name and permission code, never by hardcoded GUID. Publishing a tool
-- version no longer needs tools.manage; Author keeps tools.manage (create and edit) but cannot publish.
-- Personas are global rows in tenancy.Roles, so no per-tenant seeding code exists to change.

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('tools.publish')) AS v(Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE p.Code = 'tools.publish' AND r.Name IN ('Admin', 'Project Owner', 'Approver')
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
