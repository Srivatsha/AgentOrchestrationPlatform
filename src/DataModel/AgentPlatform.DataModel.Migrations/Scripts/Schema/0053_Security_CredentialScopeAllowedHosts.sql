-- File: 0053_Security_CredentialScopeAllowedHosts.sql
-- build-connection-wizard part A1 (deliverable 7, threat model docs/architecture/threat-models/connection-wizard.md sections 5.1 and 5.3; controls W5, W6, W11).
-- PROVISIONAL NUMBER: the file name is the only thing that carries the number, so taking the next free number at merge time is a rename (the script is idempotent).
--
-- WHAT THIS ADDS
--   security.CredentialScopeHostBindings   one row per BOUND credential scope. Its existence means "this scope has a host list": from then on only listed hosts receive the
--                                          credential, even after every entry is removed (WT6: removing the last entry must not silently revert the scope to allow-anywhere).
--                                          Created by the trigger on the FIRST approval; the shared app role may INSERT it but never UPDATE or DELETE it (binding is monotonic;
--                                          an operator unbinds by hand with a DBA login).
--   security.CredentialScopeAllowedHosts   the entries: a normalised host pattern (A-label host, canonical IP, or "*." + suffix) and an explicit port, Pending until a DIFFERENT
--                                          person approves it (two-person rule, CHECK ApprovedBy <> AddedBy), at most 50 per scope, foreign key to the platform scope catalog
--                                          registry.AllowedCredentialScopes. The vault path and the connector definition hold nothing about hosts.
--   tenancy.Permissions  credentials.hosts.manage   seeded to the Admin role only (the way 0045 seeds connectors.manage).
--   connectors.ConnectionTests  new columns: Kind, RequestMethod, RequestPath, CredentialMode, PreviewJson, ProposalJson (section 5.3: credentialed tests of Draft revisions,
--                                          the test request path, a bounded response preview) and two indexes for the per-user and per-connection rate limits (W11).
--
-- NORMALISATION: HostPattern is stored in the normalised form produced by CredentialHostNormalizer (a CHECK keeps IsWildcard equal to "starts with *."). Rules that need code
-- (IDNA, IP shorthand, wildcard shape) live in code, as with BaseUrl in 0045; the database keeps only what a writer cannot be trusted with.
-- LOCK ORDER: entries are written without touching the binding except through the trigger (binding row inserted inside the approving UPDATE's transaction).
-- GRANTS: app_role SELECT and INSERT on both tables; UPDATE only (Status, ApprovedBy, ApprovedAt) and DELETE on entries; DENY UPDATE, DELETE on the binding table.
-- runner_restrictions (the Runner and the Broker only READ the lists): DENY INSERT, UPDATE, DELETE on both tables. platform_api_restrictions: DENY UPDATE on the
-- Runner-owned result columns of a connection test (the new ones included).
--
-- THROW numbers 50480-50484 are used here. Idempotent: OBJECT_ID and name guards, CREATE OR ALTER TRIGGER. A fresh database and an existing one reach the same state.
-- REVERSE: DROP TABLE security.CredentialScopeAllowedHosts; DROP TABLE security.CredentialScopeHostBindings;
--          DELETE rp FROM tenancy.RolePermissions rp JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = 'credentials.hosts.manage';
--          DELETE FROM tenancy.Permissions WHERE Code = 'credentials.hosts.manage';
--          (ConnectionTests: drop the new constraints, indexes and columns.)

-- ===================================================================================================================
-- security.CredentialScopeHostBindings
-- ===================================================================================================================

IF OBJECT_ID(N'security.CredentialScopeHostBindings', N'U') IS NULL
BEGIN
    CREATE TABLE security.CredentialScopeHostBindings (
        TenantId   UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialScopeHostBindings_Tenant REFERENCES tenancy.Tenants (TenantId),
        TargetType NVARCHAR(50)     NOT NULL,
        ScopeName  NVARCHAR(100)    NOT NULL,
        BoundAt    DATETIME2        NOT NULL CONSTRAINT DF_CredentialScopeHostBindings_BoundAt DEFAULT SYSUTCDATETIME(),
        BoundBy    UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialScopeHostBindings_BoundBy REFERENCES tenancy.Users (UserId), -- the approver of the first entry
        CONSTRAINT PK_CredentialScopeHostBindings PRIMARY KEY (TenantId, TargetType, ScopeName),
        CONSTRAINT FK_CredentialScopeHostBindings_Catalog FOREIGN KEY (TargetType, ScopeName) REFERENCES registry.AllowedCredentialScopes (TargetType, ScopeName),
        CONSTRAINT CK_CredentialScopeHostBindings_ScopeName CHECK (LEN(ScopeName) BETWEEN 1 AND 40)
    );
END
GO

-- ===================================================================================================================
-- security.CredentialScopeAllowedHosts
-- ===================================================================================================================

IF OBJECT_ID(N'security.CredentialScopeAllowedHosts', N'U') IS NULL
BEGIN
    CREATE TABLE security.CredentialScopeAllowedHosts (
        EntryId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_CredentialScopeAllowedHosts PRIMARY KEY CONSTRAINT DF_CredentialScopeAllowedHosts_Id DEFAULT NEWID(),
        TenantId    UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialScopeAllowedHosts_Tenant REFERENCES tenancy.Tenants (TenantId),
        TargetType  NVARCHAR(50)     NOT NULL,
        ScopeName   NVARCHAR(100)    NOT NULL,
        HostPattern NVARCHAR(253)    NOT NULL, -- normalised: A-label host, canonical IP text, or '*.' + suffix
        Port        INT              NOT NULL,
        IsWildcard  BIT              NOT NULL,
        Status      NVARCHAR(10)     NOT NULL CONSTRAINT DF_CredentialScopeAllowedHosts_Status DEFAULT N'Pending',
        AddedBy     UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CredentialScopeAllowedHosts_AddedBy REFERENCES tenancy.Users (UserId),
        AddedAt     DATETIME2        NOT NULL CONSTRAINT DF_CredentialScopeAllowedHosts_AddedAt DEFAULT SYSUTCDATETIME(),
        ApprovedBy  UNIQUEIDENTIFIER NULL CONSTRAINT FK_CredentialScopeAllowedHosts_ApprovedBy REFERENCES tenancy.Users (UserId),
        ApprovedAt  DATETIME2        NULL,
        RowVersion  ROWVERSION       NOT NULL,
        CONSTRAINT FK_CredentialScopeAllowedHosts_Catalog FOREIGN KEY (TargetType, ScopeName) REFERENCES registry.AllowedCredentialScopes (TargetType, ScopeName),
        CONSTRAINT UQ_CredentialScopeAllowedHosts_Entry UNIQUE (TenantId, TargetType, ScopeName, HostPattern, Port),
        CONSTRAINT CK_CredentialScopeAllowedHosts_Port CHECK (Port BETWEEN 1 AND 65535),
        CONSTRAINT CK_CredentialScopeAllowedHosts_Host CHECK (LEN(HostPattern) BETWEEN 1 AND 253),
        CONSTRAINT CK_CredentialScopeAllowedHosts_Wildcard CHECK (IsWildcard = CASE WHEN HostPattern LIKE N'*.%' THEN 1 ELSE 0 END),
        CONSTRAINT CK_CredentialScopeAllowedHosts_Status CHECK (Status IN (N'Pending', N'Active')),
        CONSTRAINT CK_CredentialScopeAllowedHosts_Approval CHECK (
            (Status = N'Pending' AND ApprovedBy IS NULL AND ApprovedAt IS NULL)
         OR (Status = N'Active' AND ApprovedBy IS NOT NULL AND ApprovedAt IS NOT NULL AND ApprovedBy <> AddedBy))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialScopeAllowedHosts_Scope' AND object_id = OBJECT_ID(N'security.CredentialScopeAllowedHosts'))
    CREATE INDEX IX_CredentialScopeAllowedHosts_Scope ON security.CredentialScopeAllowedHosts (TenantId, TargetType, ScopeName) INCLUDE (HostPattern, Port, Status);
GO

-- Pending expiry scan (entries older than 7 days are removed lazily by the list route).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialScopeAllowedHosts_Pending' AND object_id = OBJECT_ID(N'security.CredentialScopeAllowedHosts'))
    CREATE INDEX IX_CredentialScopeAllowedHosts_Pending ON security.CredentialScopeAllowedHosts (TenantId, AddedAt) WHERE Status = N'Pending';
GO

-- Rules no CHECK can express: identity columns never change, Active never goes back to Pending, at most 50 entries per scope, and the first approval of a scope binds it.
CREATE OR ALTER TRIGGER security.TR_CredentialScopeAllowedHosts_Rules
ON security.CredentialScopeAllowedHosts
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted)
    BEGIN
        IF EXISTS (
            SELECT 1
            FROM inserted i
            INNER JOIN deleted d ON d.EntryId = i.EntryId
            WHERE i.TenantId <> d.TenantId OR i.TargetType <> d.TargetType OR i.ScopeName <> d.ScopeName
               OR i.HostPattern COLLATE Latin1_General_BIN2 <> d.HostPattern COLLATE Latin1_General_BIN2
               OR i.Port <> d.Port OR i.IsWildcard <> d.IsWildcard OR i.AddedBy <> d.AddedBy OR i.AddedAt <> d.AddedAt)
            THROW 50480, 'security.CredentialScopeAllowedHosts: only the approval columns of an entry can change.', 1;

        IF EXISTS (
            SELECT 1
            FROM inserted i
            INNER JOIN deleted d ON d.EntryId = i.EntryId
            WHERE d.Status = N'Active' AND i.Status = N'Pending')
            THROW 50481, 'security.CredentialScopeAllowedHosts: an Active entry cannot go back to Pending.', 1;

        -- The first Active entry of a scope binds it (BoundBy = the approver). The binding is never removed or changed afterwards.
        INSERT INTO security.CredentialScopeHostBindings (TenantId, TargetType, ScopeName, BoundBy)
        SELECT x.TenantId, x.TargetType, x.ScopeName, x.ApprovedBy
        FROM (
            SELECT i.TenantId, i.TargetType, i.ScopeName, i.ApprovedBy,
                   ROW_NUMBER() OVER (PARTITION BY i.TenantId, i.TargetType, i.ScopeName ORDER BY i.ApprovedAt, i.EntryId) AS rn
            FROM inserted i
            INNER JOIN deleted d ON d.EntryId = i.EntryId
            WHERE d.Status = N'Pending' AND i.Status = N'Active') AS x
        WHERE x.rn = 1
          AND NOT EXISTS (
              SELECT 1 FROM security.CredentialScopeHostBindings b
              WHERE b.TenantId = x.TenantId AND b.TargetType = x.TargetType AND b.ScopeName = x.ScopeName);
    END
    ELSE
    BEGIN
        IF EXISTS (
            SELECT 1
            FROM inserted i
            WHERE (SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts h
                   WHERE h.TenantId = i.TenantId AND h.TargetType = i.TargetType AND h.ScopeName = i.ScopeName) > 50)
            THROW 50482, 'security.CredentialScopeAllowedHosts: a credential scope can hold at most 50 allowed hosts.', 1;

        IF EXISTS (SELECT 1 FROM inserted i WHERE i.Status <> N'Pending')
            THROW 50483, 'security.CredentialScopeAllowedHosts: an entry must be inserted as Pending.', 1;
    END
END;
GO

-- ===================================================================================================================
-- Permission credentials.hosts.manage (Admin only), seeded the way 0045 seeds connectors.manage
-- ===================================================================================================================

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('credentials.hosts.manage')) AS v (Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
INNER JOIN (VALUES ('Admin', 'credentials.hosts.manage')) AS m (RoleName, PermissionCode) ON m.RoleName = r.Name
INNER JOIN tenancy.Permissions p ON p.Code = m.PermissionCode
WHERE NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO

-- ===================================================================================================================
-- connectors.ConnectionTests: credentialed test of a Draft, test request path, bounded preview (section 5.3)
-- ===================================================================================================================

IF COL_LENGTH(N'connectors.ConnectionTests', N'Kind') IS NULL
    ALTER TABLE connectors.ConnectionTests ADD Kind NVARCHAR(20) NOT NULL CONSTRAINT DF_ConnectionTests_Kind DEFAULT N'Reachability';
GO

IF COL_LENGTH(N'connectors.ConnectionTests', N'RequestMethod') IS NULL
    ALTER TABLE connectors.ConnectionTests ADD RequestMethod NVARCHAR(4) NULL;
GO

IF COL_LENGTH(N'connectors.ConnectionTests', N'RequestPath') IS NULL
    ALTER TABLE connectors.ConnectionTests ADD RequestPath NVARCHAR(1024) NULL;
GO

IF COL_LENGTH(N'connectors.ConnectionTests', N'CredentialMode') IS NULL
    ALTER TABLE connectors.ConnectionTests ADD CredentialMode NVARCHAR(30) NULL;
GO

IF COL_LENGTH(N'connectors.ConnectionTests', N'PreviewJson') IS NULL
    ALTER TABLE connectors.ConnectionTests ADD PreviewJson NVARCHAR(2000) NULL;
GO

IF COL_LENGTH(N'connectors.ConnectionTests', N'ProposalJson') IS NULL
    ALTER TABLE connectors.ConnectionTests ADD ProposalJson NVARCHAR(MAX) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionTests_Kind' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    ALTER TABLE connectors.ConnectionTests ADD CONSTRAINT CK_ConnectionTests_Kind CHECK (Kind IN (N'Reachability', N'TestRequest', N'SampleRequest'));
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionTests_RequestMethod' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    ALTER TABLE connectors.ConnectionTests ADD CONSTRAINT CK_ConnectionTests_RequestMethod CHECK (RequestMethod IS NULL OR RequestMethod IN (N'GET', N'HEAD'));
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionTests_CredentialMode' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    ALTER TABLE connectors.ConnectionTests ADD CONSTRAINT CK_ConnectionTests_CredentialMode CHECK (
        CredentialMode IS NULL OR CredentialMode IN (N'NotNeeded', N'Used', N'NoScope', N'HostNotAllowed', N'NoAllowedHosts', N'CredentialFailed'));
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionTests_Preview' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    ALTER TABLE connectors.ConnectionTests ADD CONSTRAINT CK_ConnectionTests_Preview CHECK (PreviewJson IS NULL OR ISJSON(PreviewJson) = 1);
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionTests_Proposal' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    ALTER TABLE connectors.ConnectionTests ADD CONSTRAINT CK_ConnectionTests_Proposal CHECK (ProposalJson IS NULL OR (ISJSON(ProposalJson) = 1 AND DATALENGTH(ProposalJson) <= 524288));
GO

-- The rolling-window limits (W11): 10 per requesting user per 10 minutes, 20 per connection per hour.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectionTests_RequestedBy_At' AND object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    CREATE INDEX IX_ConnectionTests_RequestedBy_At ON connectors.ConnectionTests (RequestedBy, RequestedAt);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectionTests_Connection_At' AND object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    CREATE INDEX IX_ConnectionTests_Connection_At ON connectors.ConnectionTests (ConnectionId, RequestedAt);
GO

-- ===================================================================================================================
-- Grants and deny-only role restrictions
-- ===================================================================================================================

IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
BEGIN
    GRANT SELECT, INSERT ON security.CredentialScopeHostBindings TO app_role;
    GRANT SELECT, INSERT, DELETE ON security.CredentialScopeAllowedHosts TO app_role;
    GRANT UPDATE ON security.CredentialScopeAllowedHosts (Status, ApprovedBy, ApprovedAt) TO app_role;
    -- Binding is monotonic: the shared role can never change or remove it (a DBA login can, by hand).
    DENY UPDATE, DELETE ON security.CredentialScopeHostBindings TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    -- The Runner and the Credential Broker only READ the lists.
    DENY INSERT, UPDATE, DELETE ON security.CredentialScopeHostBindings TO runner_restrictions;
    DENY INSERT, UPDATE, DELETE ON security.CredentialScopeAllowedHosts TO runner_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.ConnectionTests (CredentialMode, PreviewJson, ProposalJson, RequestPath) TO platform_api_restrictions;
END
GO
