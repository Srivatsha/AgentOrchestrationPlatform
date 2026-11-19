-- File: 0049_Security_CredentialLeases.sql
-- build-connector-credentials (Tier 10), owner decisions 2026-11-18 (vault-secrets escalation E1; connector framework escalations E1 and E2).
--
-- WHAT THIS ADDS
--   1. security.CredentialLeases: one row per credential the Credential Broker issues, written BEFORE the lease is returned, so no issued
--      credential is ever unrevocable. Revoke names only the LeaseId and the Broker loads this row (scope, backend lease id, tenant, owner client),
--      so a caller can no longer forge what gets revoked. The Broker's lease reaper revokes rows past ExpiresAt with RevokedAt NULL.
--      There is NO column for the credential value: it is delivered once in the lease response and never stored.
--   2. Two service permissions for the Broker's app-to-app authentication (spec 11 and 20), granted to the existing 'agent-runner' account:
--        svc.credentials.lease   POST /credentials
--        svc.credentials.revoke  POST /credentials/revoke
--
-- COLUMNS
--   LeaseId           the Broker's lease id (PK).
--   RunId             FK execution.RunHistory (the run the credential was issued for).
--   TenantId          FK tenancy.Tenants (the run's tenant; a revoke must come from this tenant).
--   TargetType/ScopeName   same widths as security.CredentialAuditLog.
--   BackendLeaseId    the vault's lease id (an opaque id used to revoke; NOT a credential).
--   IssuedToClientId  the service client id the lease was issued to; only that client may revoke it.
--   IssuedAt/ExpiresAt/RevokedAt   UTC. ExpiresAt is the effective expiry min(vault grant, requested TTL, Broker maximum).
--   ReapAttempts/NextReapAt   the reaper's back-off for a record whose revoke keeps failing (CC-F05): a failed sweep increments the counter and sets the
--                     earliest retry time, so failing records cannot starve newer expired leases. These two (with RevokedAt) are the ONLY updatable columns.
--
-- GRANTS. 0011 grants app_role INSERT/UPDATE/DELETE on the whole security schema, which covers this table. This table is a record of what was
-- issued, so after insert only RevokedAt may change: UPDATE is DENIED on every other column and DELETE is DENIED (DENY overrides the schema
-- grant). The repository defines no SQL logins (only app_role and app_user), so there is no per-login grant to add; the Broker connects with a
-- login derived from app_role and reads tenancy.ServiceAccounts / ServiceAccountPermissions through the tenancy schema SELECT it already has
-- (0041 denies it writes there).
--
-- IDEMPOTENT: every statement is guarded, so the script is safe to run again.
-- REVERSE: DELETE FROM tenancy.ServiceAccountPermissions WHERE PermissionCode IN (N'svc.credentials.lease', N'svc.credentials.revoke');
--          DELETE FROM tenancy.ServicePermissions WHERE PermissionCode IN (N'svc.credentials.lease', N'svc.credentials.revoke');
--          DROP TABLE security.CredentialLeases;

IF OBJECT_ID('security.CredentialLeases') IS NULL
BEGIN
    CREATE TABLE security.CredentialLeases (
        LeaseId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_CredentialLeases PRIMARY KEY,
        RunId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialLeases_Run REFERENCES execution.RunHistory(RunId),
        TenantId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialLeases_Tenant REFERENCES tenancy.Tenants(TenantId),
        TargetType       NVARCHAR(50)     NOT NULL,
        ScopeName        NVARCHAR(100)    NOT NULL,
        BackendLeaseId   NVARCHAR(400)    NOT NULL,
        IssuedToClientId NVARCHAR(128)    NOT NULL,
        IssuedAt         DATETIME2        NOT NULL,
        ExpiresAt        DATETIME2        NOT NULL,
        RevokedAt        DATETIME2        NULL,
        ReapAttempts     INT              NOT NULL CONSTRAINT DF_CredentialLeases_ReapAttempts DEFAULT 0,
        NextReapAt       DATETIME2        NULL,
        CONSTRAINT CK_CredentialLeases_Lifetime CHECK (ExpiresAt > IssuedAt)
    );
    CREATE INDEX IX_CredentialLeases_Run ON security.CredentialLeases (RunId);
    -- The reaper's query: unrevoked rows by expiry. (Not a filtered index, so no QUOTED_IDENTIFIER requirement on any client.)
    CREATE INDEX IX_CredentialLeases_Reap ON security.CredentialLeases (RevokedAt, ExpiresAt);
END
GO

IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    DENY DELETE ON security.CredentialLeases TO app_role;
    DENY UPDATE ON security.CredentialLeases (RunId, TenantId, TargetType, ScopeName, BackendLeaseId, IssuedToClientId, IssuedAt, ExpiresAt) TO app_role;
END
GO

INSERT INTO tenancy.ServicePermissions (PermissionCode, Description)
SELECT v.PermissionCode, v.Description
FROM (VALUES
    (N'svc.credentials.lease',  N'Lease a connector credential from the Credential Broker for a run of the token tenant (Runner).'),
    (N'svc.credentials.revoke', N'Revoke a credential lease the caller was issued, at step end (Runner).')
) AS v(PermissionCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServicePermissions p WHERE p.PermissionCode = v.PermissionCode);
GO

INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode)
SELECT a.ServiceAccountId, v.PermissionCode
FROM (VALUES
    (N'agent-runner', N'svc.credentials.lease'),
    (N'agent-runner', N'svc.credentials.revoke')
) AS v(ClientId, PermissionCode)
JOIN tenancy.ServiceAccounts a ON a.ClientId = v.ClientId
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions x
                  WHERE x.ServiceAccountId = a.ServiceAccountId AND x.PermissionCode = v.PermissionCode);
GO
