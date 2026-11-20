-- File: 0060_Security_RetireCredentialHostsManage.sql
-- build-destination-simplification (owner decision 2026-11-20; Security Architect decision D5). PROVISIONAL NUMBER: the file name is the only thing that carries the number, so taking the next
-- free number at merge time is a rename (the script is idempotent).
--
-- WHAT THIS DOES
--   Retires the permission credentials.hosts.manage (seeded by 0053 to the Admin role): the per-scope allowed-hosts feature is gone, so the permission, every role grant of it and its catalog
--   row are removed. A credential now goes only to the destination of the connection a second person approved (the binding rule); nothing grants or checks credentials.hosts.manage any more.
--   FKs: tenancy.RolePermissions.PermissionId references tenancy.Permissions(PermissionId) (0015), so the role grants are deleted FIRST, then the catalog row.
--
-- WHAT THIS DELIBERATELY LEAVES
--   security.CredentialScopeAllowedHosts and security.CredentialScopeHostBindings (0053) stay in place, deprecated and UNREAD: no code reads or writes them. They are not dropped in this change.
--
-- Idempotent: both deletes are no-ops once the permission is gone (a fresh database that never ran 0053's seed reaches the same state). One DDL/DML step per batch.
-- REVERSE: re-run the permission seed of 0053 (INSERT tenancy.Permissions credentials.hosts.manage; grant it to the Admin role).

DELETE rp
FROM tenancy.RolePermissions rp
INNER JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
WHERE p.Code = N'credentials.hosts.manage';
GO

DELETE FROM tenancy.Permissions WHERE Code = N'credentials.hosts.manage';
GO
