-- File: 0015_IdentityAccess_PermissionsAndRolePermissions.sql
-- New scope backing component-technical-specification.md §18 / data-model-specification.md §4.1
-- (added 2026-10-02) - build-identity-access-service (Tier 4). Additive only: no existing script,
-- table, or trigger from any earlier Schema/ script is modified, and tenancy.Roles/
-- tenancy.TenantUserRoles (owned by build-multitenancy-library's 0002_Tenancy.sql) are never
-- touched by a DDL statement in this file.
--
-- NUMBERING COORDINATION (recorded in .claude/build-status.md's pre-start review for this chunk):
-- all four Tier 4 chunks add scripts to this one shared, sequentially-numbered folder. The highest
-- script at this chunk's pre-start was 0013; 0014 (both files) was reserved by
-- build-projects-service, confirmed still the case by re-listing this folder immediately before
-- this file was created. This script takes 0015.
--
-- NO NEW SECURITY-GRANTS SCRIPT IS NEEDED: 0011_SecurityGrants_AppRole.sql already grants
-- `GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::tenancy TO app_role;` - a schema-level grant that
-- automatically covers the two new tables this script creates inside that same schema. Confirmed in
-- this chunk's pre-start review; re-verified directly against 0011's own text before writing this
-- file.
--
-- **Corrected 2026-10-02 reconciliation (component spec §18 / data model §4.1):** tenancy.Roles
-- already carries four live, seeded rows from Tier 1's 0002_Tenancy.sql under a live
-- UQ_Roles_Name constraint - Viewer, Author, Approver, Admin - with real tenancy.TenantUserRoles
-- assignments already against them (45 Admin, 13 Approver at last check, including the dev-seed
-- user). This migration does NOT re-insert, rename, or otherwise touch those four rows - doing so
-- would either violate UQ_Roles_Name or mint new RoleIds and orphan every existing assignment.
-- Instead:
--   1. tenancy.Permissions / tenancy.RolePermissions are created fresh (genuinely new tables).
--   2. Exactly ONE new tenancy.Roles row is INSERTed: 'Project Owner' - the only persona with no
--      pre-existing row to reuse, since project-scoped resource management is net-new.
--   3. RolePermissions rows for the four EXISTING personas are attached by looking up their
--      RoleId via `SELECT RoleId FROM tenancy.Roles WHERE Name = '<existing name>'` - never a
--      hardcoded GUID, and never a second INSERT into tenancy.Roles for a name that already exists.
-- This is the "zero-blast-radius reconciliation" component spec §18's Responsibility section
-- describes: no existing RoleId changes identity, and build-approvals-hitl's
-- OverrideRoleName/EscalationRoleName (both default to the literal string "Admin") keep resolving
-- correctly, because the row named "Admin" is never touched.

CREATE TABLE tenancy.Permissions (
    PermissionId UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Code         NVARCHAR(100) NOT NULL,
    CONSTRAINT UQ_Permissions_Code UNIQUE (Code)
);

-- Permission codes per component spec §18's reconciled table (extendable by later chunks without a
-- code change here - OCP, per that section's own SOLID discussion).
INSERT INTO tenancy.Permissions (Code) VALUES
    ('runs.view'),
    ('runs.start'),
    ('approvals.resolve'),
    ('projects.manage'),
    ('queues.manage'),
    ('assets.manage'),
    ('personas.manage');

CREATE TABLE tenancy.RolePermissions (
    RoleId       UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    PermissionId UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Permissions(PermissionId),
    PRIMARY KEY (RoleId, PermissionId)
);

-- The one, and only, new persona row. Everything else below attaches to EXISTING RoleIds.
INSERT INTO tenancy.Roles (Name) VALUES ('Project Owner');

-- Grants per component spec §18's reconciled table:
--   Admin        -> every permission code
--   Project Owner -> everything except personas.manage
--   Author       -> runs.view, runs.start, queues.manage, assets.manage
--   Approver     -> runs.view, approvals.resolve
--   Viewer       -> runs.view only
-- Expressed as a single set-based INSERT ... SELECT, joined by Name/Code rather than hardcoded
-- GUIDs, so this script never needs to know (or guess) the real, already-live RoleIds for the four
-- existing roles - it reads them, live, from tenancy.Roles itself.
INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE
    (r.Name = 'Admin')
    OR (r.Name = 'Project Owner' AND p.Code <> 'personas.manage')
    OR (r.Name = 'Author' AND p.Code IN ('runs.view', 'runs.start', 'queues.manage', 'assets.manage'))
    OR (r.Name = 'Approver' AND p.Code IN ('runs.view', 'approvals.resolve'))
    OR (r.Name = 'Viewer' AND p.Code = 'runs.view');
GO
