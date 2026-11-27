-- File: 0071_Security_CredentialPresenceChecks.sql
-- build-project-connections revision 3 (owner, 2026-11-26: logins come only from the vault; the platform never takes a username or password). Numbered 0071 (master's last was 0068, this branch
-- has 0069 and 0070; take the next free number at merge: the script is idempotent and the file name is the only carrier). Security design amendments SE-R02 (grants by DENY only) and SE-R07
-- (no silent reuse of a scope).
--
-- WHAT THIS ADDS
--   security.CredentialPresenceChecks   The queue of "is this login in the vault?" questions. The PLATFORM API never touches a credentials/* entry, not even its metadata: it INSERTS a
--                                       Pending row, and the Credential Broker (the only component with a vault identity for customer logins) claims it, asks the backend for the entry's EXISTENCE
--                                       only (never its value), and writes the answer here. Never a username, password, vault path, entry name or error text.
--     CheckId                  the id the Console polls with.
--     TenantId, TargetType, ScopeName   the pair asked about (TargetType Browser, Relational or Mailbox: the three logins by name). The Broker re-validates both segments, the tenant's
--                                       security.TenantCredentialScopes row and the requester before any vault call (SE-R03).
--     RequestedBy, RequestedAt          who asked and when.
--     Status                   Pending | Done | Failed. Failed is a row the Broker could not or would not check (invalid pair, unknown scope row, requester not in the tenant) or a Pending row
--                              that went stale (older than 5 minutes); its Result is Unknown.
--     Result                   Present | Absent | Unknown (NULL while Pending). A vault error, timeout or permission problem is Unknown, NEVER Absent (SE-R04).
--     CheckedAt                when the Broker closed the row.
--     ClaimedAt                when a Broker claimed the row (the claim is atomic: UPDATE ... OUTPUT with READPAST). A claimed row that never finishes is closed Failed / Unknown after 5 minutes
--                              so it cannot block the one-Pending index.
--   One Pending row per (tenant, pair): a filtered unique index. A second request while one is Pending is answered with the existing check id.
--   security.TenantCredentialScopes.CreatedAsLoginAt (SE-R07): set when a login is created for the scope (the Credential asset is created and the scope row marks it), so the pair is Taken from then
--     on even if the asset is later deleted: no silent reuse of a vault entry name. LoginWrittenBy and LoginWrittenAt keep their old meaning for rows written before revision 3.
--
-- GRANTS BY DENY ONLY (SE-R02). 0011 grants app_role the whole security schema, so app_role keeps SELECT, INSERT and UPDATE here and gets NO DENY. The restricted roles are deny-only:
--   platform_api_restrictions   DENY UPDATE, DELETE   (the Platform API may read and insert, never update or delete a check).
--   runner_restrictions         DENY INSERT, DELETE, and DENY UPDATE on CheckId, TenantId, TargetType, ScopeName, RequestedBy, RequestedAt, so the Broker (a member) may update only Status, Result,
--                               CheckedAt and ClaimedAt. Residual risk (threat note): the Runner shares this role and could write the same four columns; the answer is display-only and accepted.
--
-- ERROR NUMBERS: none. CHECK violations raise 547, unique violations 2627/2601, DENYs 229/230.
-- IDEMPOTENT: every statement is guarded, so the script is safe to run again.
-- REVERSE: DROP TABLE security.CredentialPresenceChecks; ALTER TABLE security.TenantCredentialScopes DROP COLUMN CreatedAsLoginAt;

SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'security.TenantCredentialScopes', N'U') IS NOT NULL AND COL_LENGTH(N'security.TenantCredentialScopes', N'CreatedAsLoginAt') IS NULL
BEGIN
    ALTER TABLE security.TenantCredentialScopes ADD CreatedAsLoginAt DATETIME2 NULL;
END
GO

IF OBJECT_ID(N'security.CredentialPresenceChecks', N'U') IS NULL
BEGIN
    CREATE TABLE security.CredentialPresenceChecks (
        CheckId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_CredentialPresenceChecks_Id DEFAULT NEWID(),
        TenantId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialPresenceChecks_Tenant REFERENCES tenancy.Tenants(TenantId),
        TargetType    NVARCHAR(50)     NOT NULL,
        ScopeName     NVARCHAR(40)     NOT NULL,
        RequestedBy   UNIQUEIDENTIFIER NOT NULL,
        RequestedAt   DATETIME2        NOT NULL CONSTRAINT DF_CredentialPresenceChecks_RequestedAt DEFAULT SYSUTCDATETIME(),
        [Status]      NVARCHAR(10)     NOT NULL CONSTRAINT DF_CredentialPresenceChecks_Status DEFAULT N'Pending',
        Result        NVARCHAR(10)     NULL,
        CheckedAt     DATETIME2        NULL,
        ClaimedAt     DATETIME2        NULL,
        CONSTRAINT PK_CredentialPresenceChecks PRIMARY KEY (CheckId),
        CONSTRAINT CK_CredentialPresenceChecks_Target CHECK (TargetType IN (N'Browser', N'Relational', N'Mailbox')),
        CONSTRAINT CK_CredentialPresenceChecks_Status CHECK ([Status] IN (N'Pending', N'Done', N'Failed')),
        CONSTRAINT CK_CredentialPresenceChecks_Result CHECK (Result IS NULL OR Result IN (N'Present', N'Absent', N'Unknown')),
        CONSTRAINT CK_CredentialPresenceChecks_State CHECK (
            ([Status] = N'Pending' AND Result IS NULL AND CheckedAt IS NULL)
            OR ([Status] = N'Done' AND Result IS NOT NULL AND CheckedAt IS NOT NULL)
            OR ([Status] = N'Failed' AND Result = N'Unknown' AND CheckedAt IS NOT NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CredentialPresenceChecks_OnePending' AND object_id = OBJECT_ID(N'security.CredentialPresenceChecks'))
    CREATE UNIQUE INDEX UX_CredentialPresenceChecks_OnePending ON security.CredentialPresenceChecks (TenantId, TargetType, ScopeName) WHERE [Status] = N'Pending';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialPresenceChecks_Claim' AND object_id = OBJECT_ID(N'security.CredentialPresenceChecks'))
    CREATE INDEX IX_CredentialPresenceChecks_Claim ON security.CredentialPresenceChecks (RequestedAt) WHERE [Status] = N'Pending';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialPresenceChecks_Latest' AND object_id = OBJECT_ID(N'security.CredentialPresenceChecks'))
    CREATE INDEX IX_CredentialPresenceChecks_Latest ON security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedAt DESC);
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE, DELETE ON security.CredentialPresenceChecks TO platform_api_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, DELETE ON security.CredentialPresenceChecks TO runner_restrictions;
    DENY UPDATE ON security.CredentialPresenceChecks (CheckId, TenantId, TargetType, ScopeName, RequestedBy, RequestedAt) TO runner_restrictions;
END
GO
