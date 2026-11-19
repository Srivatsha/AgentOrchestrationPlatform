-- File: 0049_Audit_PlatformAudit.sql
-- build-connector-credentials part 1b (Tier 10), owner requirement 2026-11-18: "Make sure extensive audit logs are written. Capture the caller, called IP,
-- machine name, caller identity and other additional fields." A SHARED, platform-wide, append-only audit store (docs/audit.md). This chunk uses it on the
-- credential paths; build-platform-audit moves the other components onto it.
--
-- WHAT THIS ADDS
--   1. Schema audit.
--   2. audit.AuditEvents: one row per audited event, with the common columns (who called, from where, which process answered, what it targeted, the
--      outcome) and a JSON Attributes column for event-specific fields (allow-listed per event type in the application's catalog). Rows are chained: each row
--      stores PrevHash (the previous row's Hash) and Hash = SHA-256(PrevHash || canonical serialization of the row). ONE global chain (ChainId = 1);
--      appends are serialized by sp_getapplock inside the insert transaction, so concurrent writers cannot fork the chain.
--      No foreign keys on purpose: a denial for an unknown run or an unknown tenant must still be recordable.
--      No email, display name or other personal data: UserId only (it resolves through IdentityAccess), so the append-only table never holds data that
--      would have to be erased.
--   3. audit.AuditPurgeAnchors: where the verifiable chain starts after a purge (last purged sequence and hash).
--   4. audit.PurgeOldEvents: the ONLY way rows leave audit.AuditEvents. EXECUTE AS OWNER, takes the chain lock, deletes rows older than the cutoff from the
--      OLD END of the chain only (never the newest row), records the anchor, refuses a cutoff younger than 30 days. The application calls it in a transaction
--      that also appends the AuditPurged event.
--   5. The permission audit.read (granted to Admin by role name, never by GUID) for the Admin read API.
--
-- GRANTS. app_role (every service's login derives from it; 0011) gets SELECT and INSERT on audit.AuditEvents and SELECT on audit.AuditPurgeAnchors ONLY.
-- UPDATE, DELETE and ALTER (the TRUNCATE right) are DENIED on both tables. The purge runs as the procedure owner, reached through the role audit_purge_role
-- (EXECUTE only), whose member user audit_purge_user (no login) exists for the tests and as the pattern for a deployment's purge login.
--
-- IDEMPOTENT: every statement is guarded, so the script is safe to run again.
-- REVERSE: DELETE FROM tenancy.RolePermissions WHERE PermissionId IN (SELECT PermissionId FROM tenancy.Permissions WHERE Code = 'audit.read');
--          DELETE FROM tenancy.Permissions WHERE Code = 'audit.read';
--          DROP PROCEDURE audit.PurgeOldEvents; DROP TABLE audit.AuditPurgeAnchors; DROP TABLE audit.AuditEvents; DROP SCHEMA audit;

IF SCHEMA_ID('audit') IS NULL
    EXEC('CREATE SCHEMA audit');
GO

IF OBJECT_ID('audit.AuditEvents') IS NULL
BEGIN
    CREATE TABLE audit.AuditEvents (
        ChainId              INT              NOT NULL,
        Sequence             BIGINT           NOT NULL,
        EventId              UNIQUEIDENTIFIER NOT NULL,
        OccurredAtUtc        DATETIME2(7)     NOT NULL,
        Category             NVARCHAR(40)     NOT NULL,
        EventType            NVARCHAR(100)    NOT NULL,
        Outcome              NVARCHAR(10)     NOT NULL,
        ReasonCode           NVARCHAR(60)     NULL,
        CorrelationId        NVARCHAR(100)    NULL,
        TraceId              NVARCHAR(64)     NULL,
        TenantId             UNIQUEIDENTIFIER NULL,
        ProjectId            UNIQUEIDENTIFIER NULL,
        RunId                UNIQUEIDENTIFIER NULL,
        WorkflowId           UNIQUEIDENTIFIER NULL,
        WorkflowVersionId    UNIQUEIDENTIFIER NULL,
        NodeId               NVARCHAR(100)    NULL,
        PrincipalType        NVARCHAR(10)     NOT NULL,
        ServiceAccountId     UNIQUEIDENTIFIER NULL,
        ClientId             NVARCHAR(128)    NULL,
        UserId               UNIQUEIDENTIFIER NULL,
        PersonaAtTime        NVARCHAR(200)    NULL,
        TokenId              NVARCHAR(100)    NULL,
        TokenIssuer          NVARCHAR(200)    NULL,
        TokenAudience        NVARCHAR(200)    NULL,
        CallerIp             NVARCHAR(45)     NULL,
        ForwardedFor         NVARCHAR(45)     NULL,
        CallerHostReported   NVARCHAR(255)    NULL,
        UserAgent            NVARCHAR(256)    NULL,
        CalledMachine        NVARCHAR(255)    NULL,
        CalledProcessId      INT              NULL,
        CalledService        NVARCHAR(100)    NULL,
        CalledServiceVersion NVARCHAR(50)     NULL,
        CalledEndpoint       NVARCHAR(300)    NULL,
        TargetSystem         NVARCHAR(100)    NULL,
        TargetType           NVARCHAR(50)     NULL,
        ScopeName            NVARCHAR(100)    NULL,
        [Role]               NVARCHAR(100)    NULL,
        LeaseId              UNIQUEIDENTIFIER NULL,
        RequestedTtlSeconds  INT              NULL,
        GrantedTtlSeconds    INT              NULL,
        VaultProvider        NVARCHAR(50)     NULL,
        DurationMs           INT              NULL,
        Attributes           NVARCHAR(MAX)    NOT NULL CONSTRAINT DF_AuditEvents_Attributes DEFAULT N'{}',
        PrevHash             BINARY(32)       NOT NULL,
        Hash                 BINARY(32)       NOT NULL,
        CONSTRAINT PK_AuditEvents PRIMARY KEY CLUSTERED (ChainId, Sequence),
        CONSTRAINT UQ_AuditEvents_EventId UNIQUE (EventId),
        CONSTRAINT CK_AuditEvents_Outcome CHECK (Outcome IN (N'Granted', N'Denied', N'Error')),
        CONSTRAINT CK_AuditEvents_PrincipalType CHECK (PrincipalType IN (N'User', N'Service', N'Anonymous')),
        CONSTRAINT CK_AuditEvents_Attributes CHECK (ISJSON(Attributes) = 1)
    );
    CREATE INDEX IX_AuditEvents_Tenant_Time ON audit.AuditEvents (TenantId, OccurredAtUtc, Sequence);
    CREATE INDEX IX_AuditEvents_Time ON audit.AuditEvents (OccurredAtUtc, Sequence);
    CREATE INDEX IX_AuditEvents_Run ON audit.AuditEvents (RunId);
END
GO

IF OBJECT_ID('audit.AuditPurgeAnchors') IS NULL
BEGIN
    CREATE TABLE audit.AuditPurgeAnchors (
        ChainId              INT          NOT NULL,
        PurgedThroughSequence BIGINT      NOT NULL,
        PurgedThroughHash    BINARY(32)   NOT NULL,
        PurgedAtUtc          DATETIME2(7) NOT NULL,
        RowsPurged           BIGINT       NOT NULL,
        CONSTRAINT PK_AuditPurgeAnchors PRIMARY KEY (ChainId, PurgedThroughSequence)
    );
END
GO

-- The purge procedure. CREATE OR ALTER keeps the script re-runnable. WITH EXECUTE AS OWNER: the caller needs only EXECUTE; the delete runs as the owner,
-- for whom the app_role DENY does not apply. It must run inside the caller's transaction (the AuditPurged event is appended in the same one).
CREATE OR ALTER PROCEDURE audit.PurgeOldEvents
    @ChainId        INT,
    @CutoffUtc      DATETIME2(7),
    @RowsPurged     BIGINT        OUTPUT,
    @FromUtc        DATETIME2(7)  OUTPUT,
    @ToUtc          DATETIME2(7)  OUTPUT,
    @AnchorSequence BIGINT        OUTPUT,
    @AnchorHash     BINARY(32)    OUTPUT
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    SET @RowsPurged = 0; SET @FromUtc = NULL; SET @ToUtc = NULL; SET @AnchorSequence = NULL; SET @AnchorHash = NULL;

    IF @@TRANCOUNT = 0
        THROW 50010, 'audit.PurgeOldEvents must run inside a transaction.', 1;

    -- Governed retention floor: nothing younger than 30 days can be purged, whatever the caller passes.
    IF @CutoffUtc > DATEADD(DAY, -30, SYSUTCDATETIME())
        THROW 50011, 'audit.PurgeOldEvents refuses a cutoff younger than 30 days.', 1;

    -- The same chain lock the appenders take (owner: the transaction), so no append runs while the old end is cut.
    DECLARE @lock INT;
    DECLARE @resource NVARCHAR(255) = N'audit-chain-' + CAST(@ChainId AS NVARCHAR(11));
    EXEC @lock = sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
    IF @lock < 0
        THROW 50012, 'audit.PurgeOldEvents could not take the chain lock.', 1;

    -- The first row to KEEP: the first (lowest sequence) row not older than the cutoff. Rows are purged from the old end only, so a row older than the
    -- cutoff that sits after a younger one stays (time is not strictly monotone across hosts). When every row is old, the newest row is kept.
    DECLARE @keepFrom BIGINT;
    SELECT @keepFrom = MIN(Sequence) FROM audit.AuditEvents WHERE ChainId = @ChainId AND OccurredAtUtc >= @CutoffUtc;
    IF @keepFrom IS NULL
        SELECT @keepFrom = MAX(Sequence) FROM audit.AuditEvents WHERE ChainId = @ChainId;
    IF @keepFrom IS NULL
        RETURN;

    SELECT @RowsPurged = COUNT_BIG(*), @FromUtc = MIN(OccurredAtUtc), @ToUtc = MAX(OccurredAtUtc)
    FROM audit.AuditEvents WHERE ChainId = @ChainId AND Sequence < @keepFrom;

    IF @RowsPurged = 0
        RETURN;

    SELECT TOP (1) @AnchorSequence = Sequence, @AnchorHash = Hash
    FROM audit.AuditEvents WHERE ChainId = @ChainId AND Sequence < @keepFrom ORDER BY Sequence DESC;

    DELETE FROM audit.AuditEvents WHERE ChainId = @ChainId AND Sequence < @keepFrom;

    INSERT INTO audit.AuditPurgeAnchors (ChainId, PurgedThroughSequence, PurgedThroughHash, PurgedAtUtc, RowsPurged)
    VALUES (@ChainId, @AnchorSequence, @AnchorHash, SYSUTCDATETIME(), @RowsPurged);
END
GO

IF DATABASE_PRINCIPAL_ID('audit_purge_role') IS NULL
    CREATE ROLE audit_purge_role;
GO

IF DATABASE_PRINCIPAL_ID('audit_purge_user') IS NULL
    CREATE USER audit_purge_user WITHOUT LOGIN;
GO

IF NOT EXISTS (SELECT 1 FROM sys.database_role_members m
               WHERE m.role_principal_id = DATABASE_PRINCIPAL_ID('audit_purge_role') AND m.member_principal_id = DATABASE_PRINCIPAL_ID('audit_purge_user'))
    ALTER ROLE audit_purge_role ADD MEMBER audit_purge_user;
GO

GRANT EXECUTE ON OBJECT::audit.PurgeOldEvents TO audit_purge_role;
-- The purge role also appends (it writes the AuditPurged event in the same transaction) and reads.
GRANT SELECT, INSERT ON audit.AuditEvents TO audit_purge_role;
GRANT SELECT ON audit.AuditPurgeAnchors TO audit_purge_role;
DENY UPDATE, DELETE, ALTER ON audit.AuditEvents TO audit_purge_role;
GO

IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    GRANT SELECT, INSERT ON audit.AuditEvents TO app_role;
    GRANT SELECT ON audit.AuditPurgeAnchors TO app_role;
    DENY UPDATE, DELETE, ALTER ON audit.AuditEvents TO app_role;
    DENY INSERT, UPDATE, DELETE, ALTER ON audit.AuditPurgeAnchors TO app_role;
END
GO

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('audit.read')) AS v(Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE p.Code = 'audit.read' AND r.Name = 'Admin'
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
