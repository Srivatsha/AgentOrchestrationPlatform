-- File: 0041_Tenancy_ServiceAccountsDenyWrites.sql
-- Why: 0011_SecurityGrants_AppRole.sql grants app_role INSERT/UPDATE/DELETE on the whole tenancy schema, which
-- would include the service-account tables created by 0040. Those tables decide what each machine caller
-- (agent-runner, trigger-scheduler) may do, and NO runtime code path writes them (rows come from migration seeds
-- only, which run as the migration login, not app_role). A compromised API login could otherwise grant itself
-- service permissions. DENY overrides the schema-wide GRANT, so app_role keeps SELECT and loses writes here.
-- Idempotent: DENY on an already-denied permission is a no-op.

IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON tenancy.ServiceAccounts TO app_role;
    DENY INSERT, UPDATE, DELETE ON tenancy.ServicePermissions TO app_role;
    DENY INSERT, UPDATE, DELETE ON tenancy.ServiceAccountPermissions TO app_role;
END
GO
