-- File: 0062_Connectors_ApproverPublishesConnections.sql
-- build-starter-agents (phase 2, revision 1): the seeded Approver persona can approve connections.
-- Migration 0045 seeded connectors.publish to Admin only, so a tenant whose Admins had all worked on a connection draft had nobody who could approve it
-- (maker-checker refuses contributors). Approver already holds agents.view (0033), which is every read the Connections page and the approval panel need,
-- so this migration adds ONLY connectors.publish to Approver. It does not grant connectors.manage: an Approver still cannot create, edit, test, discover, archive or withdraw.
-- Additive and idempotent: personas are global rows in tenancy.Roles, so one role-name join covers every tenant that has the Approver persona; no GUID is hardcoded.

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE p.Code = 'connectors.publish' AND r.Name = 'Approver'
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
