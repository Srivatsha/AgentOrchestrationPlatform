-- File: 0050_Security_ProbeLeases.sql
-- build-connector-credentials part 3: the credentialed "Test connection". A connection test has no run, so the Credential Broker's run-bound lease cannot serve it.
-- Owner/Security Architect decision: a separate, tightly bounded run-less PROBE lease (POST /credentials/probe).
--
-- WHAT THIS CHANGES
--   1. security.CredentialLeases.RunId becomes NULLable and the table gains ConnectionTestId (UNIQUEIDENTIFIER NULL). A CHECK demands that EXACTLY ONE of the two is
--      set: a lease belongs to a run or to a connection test, never both and never neither.
--   2. No foreign key from ConnectionTestId to connectors.ConnectionTests (the brief asked for one "if feasible"; it is not): the Runner's sweep DELETEs finished tests
--      after 30 days, while this table is append-only (DELETE is denied), so a foreign key would make the sweep fail for any tested connection that ever had a probe
--      lease. The Broker verifies the row at request time instead (it must exist, be Running, and belong to the token's tenant). Same reasoning as audit.AuditEvents.RunId.
--   3. A filtered UNIQUE index allows at most ONE UNREVOKED probe lease per connection test (a second request while one is outstanding is refused, race-safe at the
--      database); a re-request is possible only after the first was revoked.
--   4. Permission svc.credentials.probe in tenancy.ServicePermissions, granted ONLY to the service account that runs ConnectionTestWorker: 'agent-runner'.
--   5. The existing permission model of the table is kept: DENY DELETE, and DENY UPDATE on every column but RevokedAt (the new column is added to the list).
--
-- IDEMPOTENT: every statement is guarded, so the script is safe to run again. One DDL step per batch.
-- REVERSE: DELETE FROM tenancy.ServiceAccountPermissions WHERE PermissionCode = N'svc.credentials.probe';
--          DELETE FROM tenancy.ServicePermissions WHERE PermissionCode = N'svc.credentials.probe';
--          DROP INDEX UX_CredentialLeases_OpenProbe, IX_CredentialLeases_Probe ON security.CredentialLeases;
--          ALTER TABLE security.CredentialLeases DROP CONSTRAINT CK_CredentialLeases_Owner;
--          (delete probe rows, then) ALTER TABLE security.CredentialLeases DROP COLUMN ConnectionTestId; ALTER COLUMN RunId UNIQUEIDENTIFIER NOT NULL.

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'security.CredentialLeases') AND name = N'RunId' AND is_nullable = 0)
BEGIN
    ALTER TABLE security.CredentialLeases ALTER COLUMN RunId UNIQUEIDENTIFIER NULL;
END
GO

IF COL_LENGTH(N'security.CredentialLeases', N'ConnectionTestId') IS NULL
BEGIN
    ALTER TABLE security.CredentialLeases ADD ConnectionTestId UNIQUEIDENTIFIER NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_CredentialLeases_Owner' AND parent_object_id = OBJECT_ID(N'security.CredentialLeases'))
BEGIN
    ALTER TABLE security.CredentialLeases ADD CONSTRAINT CK_CredentialLeases_Owner CHECK (
        (RunId IS NOT NULL AND ConnectionTestId IS NULL) OR (RunId IS NULL AND ConnectionTestId IS NOT NULL));
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CredentialLeases_OpenProbe' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
BEGIN
    -- At most one unrevoked probe lease per test. (A filtered index: clients must run with QUOTED_IDENTIFIER ON, which SqlClient and EF Core do by default.)
    CREATE UNIQUE INDEX UX_CredentialLeases_OpenProbe ON security.CredentialLeases (ConnectionTestId) WHERE ConnectionTestId IS NOT NULL AND RevokedAt IS NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialLeases_Probe' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
BEGIN
    -- The per-tenant, per-hour probe count (the probe cap and the hourly lease quota).
    CREATE INDEX IX_CredentialLeases_Probe ON security.CredentialLeases (TenantId, IssuedAt) INCLUDE (ConnectionTestId);
END
GO

IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    DENY UPDATE ON security.CredentialLeases (ConnectionTestId) TO app_role;
END
GO

INSERT INTO tenancy.ServicePermissions (PermissionCode, Description)
SELECT v.PermissionCode, v.Description
FROM (VALUES
    (N'svc.credentials.probe', N'Lease a short-lived connector credential for ONE claimed connection test of the token tenant (the Runner''s test-connection worker); no run needed.')
) AS v(PermissionCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServicePermissions p WHERE p.PermissionCode = v.PermissionCode);
GO

INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode)
SELECT a.ServiceAccountId, v.PermissionCode
FROM (VALUES
    (N'agent-runner', N'svc.credentials.probe')
) AS v(ClientId, PermissionCode)
JOIN tenancy.ServiceAccounts a ON a.ClientId = v.ClientId
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions x
                  WHERE x.ServiceAccountId = a.ServiceAccountId AND x.PermissionCode = v.PermissionCode);
GO
