-- File: 0078_Security_OperatorPersona.sql
-- build-standard-test-users (queue step 16, owner decision 2026-11-29): a real "Operator" persona for people who watch and run
-- workflows without authoring them: start, re-run (run again) and cancel runs, see run and step details, work the queues.
-- Permissions, existing codes only: workflows.view, runs.view, runs.start, runs.cancel, queues.manage.
-- NOT granted: any authoring, publish, promote, approvals, connections, users, personas, tenant settings or admin code, and not
-- assets.manage (it also writes assets and no read-only assets code exists today).
-- Personas are global rows in tenancy.Roles (a user's persona is scoped per tenant in tenancy.TenantUserRoles), so one global row
-- reaches every existing and every future tenant; there is no per-tenant persona creation to extend.
-- Additive and idempotent: the role is inserted only when no row named 'Operator' exists (UQ_Roles_Name), the grants only when
-- missing, and every role and permission is joined by name or code, never by a hard-coded id. No trigger, no destructive statement.

INSERT INTO tenancy.Roles (Name)
SELECT 'Operator'
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Roles WHERE Name = 'Operator');
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
JOIN tenancy.Permissions p ON p.Code IN ('workflows.view', 'runs.view', 'runs.start', 'runs.cancel', 'queues.manage')
WHERE r.Name = 'Operator'
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
