-- File: 0011_SecurityGrants_AppRole.sql
-- Cross-cutting integrity rule from data-model-specification.md §6:
-- "Insert-only audit tables" - security.CredentialAuditLog and
-- registry.PromotionHistory must have UPDATE/DELETE revoked from every
-- application database role, enforced at the database-role level rather than
-- left to application-code convention.
--
-- This is the one script in the migration set that also establishes the
-- baseline "application role" itself (app_role): every Tier 2 service's own
-- DbContext/connection is expected to eventually run as a member of this
-- role (or an equivalent one derived from it) rather than as db_owner. A
-- broad per-schema CRUD grant is given first, and the two explicit DENYs are
-- applied after - DENY always wins over GRANT in SQL Server's permission
-- evaluation, so the broad grant above can never silently reopen either
-- audited table even if a future script grants access again by mistake.
--
-- app_user is a database user with no server login, added to app_role purely
-- so this chunk (and anyone auditing it later) can prove the DENY is real
-- in-session via `EXECUTE AS USER = 'app_user'; ...; REVERT;` without needing
-- a separate SQL login/password to be provisioned on the instance.

CREATE ROLE app_role;
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::ref           TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::tenancy       TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::registry      TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::execution     TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::hitl          TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::security      TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::knowledge     TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::connectors    TO app_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::observability TO app_role;
GO

-- Insert-only audit tables (§6): UPDATE/DELETE explicitly denied, not left to
-- "nobody does this in application code" convention.
DENY UPDATE, DELETE ON security.CredentialAuditLog TO app_role;
DENY UPDATE, DELETE ON registry.PromotionHistory   TO app_role;
GO

CREATE USER app_user WITHOUT LOGIN;
GO
ALTER ROLE app_role ADD MEMBER app_user;
GO
