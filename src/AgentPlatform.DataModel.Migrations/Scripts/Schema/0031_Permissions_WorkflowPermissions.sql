-- File: 0031_Permissions_WorkflowPermissions.sql
-- build-permission-enforcement (Tier 7), component-technical-specification.md section 20 Decisions.
-- Additive and idempotent: seeds the three Workflow Registry permission codes and attaches them to
-- the five seeded personas. runs.cancel already exists (0030, Admin / Project Owner / Author) and is
-- not touched here.
--   workflows.view    -> Admin, Project Owner, Author, Approver, Viewer
--   workflows.author  -> Admin, Project Owner, Author
--   workflows.promote -> Admin, Project Owner, Approver
-- Grants are joined by role name and permission code, never by hardcoded GUID.

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('workflows.view'), ('workflows.author'), ('workflows.promote')) AS v(Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE (
        (p.Code = 'workflows.view'    AND r.Name IN ('Admin', 'Project Owner', 'Author', 'Approver', 'Viewer'))
     OR (p.Code = 'workflows.author'  AND r.Name IN ('Admin', 'Project Owner', 'Author'))
     OR (p.Code = 'workflows.promote' AND r.Name IN ('Admin', 'Project Owner', 'Approver'))
      )
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
