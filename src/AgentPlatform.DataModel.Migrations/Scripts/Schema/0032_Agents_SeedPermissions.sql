-- File: 0032_Agents_SeedPermissions.sql
-- build-agent-catalog (Tier 10), component-technical-specification.md section 21 Decisions.
-- Additive and idempotent: seeds the four agent-catalog permission codes and attaches them to the
-- five seeded personas, joined by role name and permission code, never by hardcoded GUID.
--   agents.view    -> Admin, Project Owner, Author, Approver, Viewer
--   agents.manage  -> Admin, Project Owner, Author
--   agents.publish -> Admin, Project Owner, Approver
--   tools.manage   -> Admin, Project Owner, Author
-- Personas are global rows in tenancy.Roles, so no per-tenant seeding code exists to change.

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('agents.view'), ('agents.manage'), ('agents.publish'), ('tools.manage')) AS v(Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE (
        (p.Code = 'agents.view'    AND r.Name IN ('Admin', 'Project Owner', 'Author', 'Approver', 'Viewer'))
     OR (p.Code = 'agents.manage'  AND r.Name IN ('Admin', 'Project Owner', 'Author'))
     OR (p.Code = 'agents.publish' AND r.Name IN ('Admin', 'Project Owner', 'Approver'))
     OR (p.Code = 'tools.manage'   AND r.Name IN ('Admin', 'Project Owner', 'Author'))
      )
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
