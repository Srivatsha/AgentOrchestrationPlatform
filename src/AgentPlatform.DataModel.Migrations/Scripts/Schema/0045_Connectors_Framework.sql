-- File: 0045_Connectors_Framework.sql
-- build-connector-framework (Tier 10). Schema layer of the connector framework: tenant-defined connector definitions and
-- connections as versioned data, definition-backed tools, the artifact store's metadata, the two N9 restriction roles and
-- the new permissions. Build spec: docs/architecture/threat-models/connector-framework.md (section 6.2 D1-D13 is the
-- design, section 7 the controls C1-C52); ADR 0001. The migration number is provisional; the Architect renumbers at finish.
--
-- Objects created
--   connectors.ConnectorDefinitions         D1. One row per tenant-defined connector: tenant, key (unique per tenant), engine,
--                                           provider, display fields, archive audit. Engine/provider/key/tenant are frozen for
--                                           the life of the row (trigger 50351): they are the identity every version shares.
--   connectors.ConnectorDefinitionVersions  D1. The manifest versions. Status Draft < Published < Deprecated < Archived,
--                                           forward only. Published-and-later content is immutable. One Draft per definition.
--   connectors.Connections                  D4. A named binding of a definition to a base URL and credential scope, tenant-wide.
--                                           Holds only name, description and the pointer to the Active revision.
--   connectors.ConnectionRevisions          D4. The security-relevant fields (base URL, parameters, credential target and scope,
--                                           record cap) live ONLY here, immutable once Active. Draft -> Active needs a different
--                                           user (trigger). One Draft and one Active per connection.
--   connectors.ConnectionTests              D11. Test-connection queue: ids, status, generic result code only. One open test per
--                                           connection (filtered unique index).
--   agents.ToolVersions (ALTERed)           gains ConnectorDefinitionVersionId, ConnectionId, DefinitionOperationKey (D5) with the
--                                           C25 CHECK, FKs, filtered indexes and the C24/C26 guard trigger; also MaxRecordsPerCall
--                                           (see Deviations). TR_ToolVersions_PublishedImmutable is ALTERed (0044 body verbatim).
--   artifacts schema                        D8. artifacts.Artifacts (metadata of encrypted result artifacts), artifacts.
--                                           TenantArtifactSettings (retention per tenant, no row = 30 days in code),
--                                           artifacts.ArtifactAccessLog (download audit, append-only for app_role, C48).
--   Roles platform_api_restrictions, runner_restrictions   N9 / C40. Deny-only roles; no GRANT is given to them. Deployment adds
--                                           the Platform API login to the first and the Runner login to the second; both stay
--                                           members of app_role. A DENY on a role binds only its members.
--   Permissions connectors.manage, connectors.publish (Admin); artifacts.download (Admin, Project Owner, Author).
--
-- Deviations from the threat model (each repeated in the completion report)
--   * EngineType and Provider live on ConnectorDefinitions (D1), not on versions. C3 lists them among the frozen version
--     columns; they are frozen on the definition row instead (stronger: for all versions, from insert).
--   * IconKey is format-checked here ([a-z0-9-], 1..50); the fixed icon list (C16) is owned by the validator in code so adding
--     an icon is not a migration.
--   * agents.ToolVersions also gains MaxRecordsPerCall INT NULL CHECK 1..1000 ("tool cap CHECK 1..1000" in C34 and "tool cap if
--     set" in D7 need a column; D5 lists none, and a definition tool's OperationConfigJson is '{}'). NULL = no tool cap. Allowed
--     only on definition-backed tools.
--   * TenantArtifactSettings carries UpdatedAt and UpdatedByUserId like agents.TenantAgentSettings (0038).
--   * ArtifactAccessLog.Outcome is CHECK ('Granted','Denied','IntegrityFailed','Unavailable'); Unavailable is a backend read failure (S2). C48 names the column but not the values.
--   * C40 lists "engine-provider rows": no such table exists in this design (D1 does not project into the registry), so none.
--
-- Error numbers raised by the triggers (THROW), range 50351-50389, unused elsewhere in the repository:
--   50351 definition identity changed                     50352 non-Draft definition version content changed
--   50353 definition version status moved backward        50354 definition version publisher is the author (C4)
--   50355 definition version inserted non-Draft           50356 non-Draft definition version deleted
--   50357 definition version key changed                  50358 definition version content changed while publishing
--   50361 connection identity changed                     50362 connection ActiveRevisionId is not an Active revision
--   50363 non-Draft revision changed (C18)                50364 illegal revision status transition
--   50365 revision activator is the author (C18)          50366 revision content changed while activating
--   50367 revision inserted non-Draft                     50368 non-Draft revision deleted
--   50369 revision key changed
--   50371 tool pin crosses tenants (C24)                  50372 tool connection's definition differs from version's (C24)
--   50373 new or changed tool pin is not a Published definition version (C26)
--   50381 artifact crosses tenants (run, project or tool)  50382 artifact identity or committed content changed
--   50383 artifact state moved backward
-- CHECK violations raise 547, unique violations 2627/2601, DENYs 229.
--
-- Grants: GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::artifacts TO app_role (connectors and agents are already granted by
-- 0011 and 0033). DENY UPDATE, DELETE on artifacts.ArtifactAccessLog to app_role (audit rows are append-only, C48). The two
-- restriction roles hold only DENYs, listed in the final section.
--
-- Lock/access order (every code path, parent before children, to avoid deadlocks):
--   tenancy rows -> connectors.ConnectorDefinitions -> ConnectorDefinitionVersions -> Connections -> ConnectionRevisions ->
--   ConnectionTests -> agents.Tools -> agents.ToolVersions -> execution.RunHistory -> artifacts.Artifacts ->
--   artifacts.ArtifactAccessLog.
--   Publish: UPDLOCK the version row, then update it. Activate a revision: UPDLOCK the Connections row first, then in this
--   order UPDATE the previous Active revision to Superseded, UPDATE the new revision to Active, UPDATE Connections.
--   ActiveRevisionId (the order keeps the one-Active unique index and the pointer trigger satisfied inside one short
--   transaction; no external call is made while any of these locks are held).
--   Concurrency tokens: [RowVersion] on versions, connections and revisions is the If-Match value (compared after UPDLOCK).
--
-- Indexes: every FK column that is joined or checked on delete has an index; filtered indexes carry the one-open rules.
--   IX_ConnectorDefinitionVersions_Tenant_Status serves the tool picker (published versions of a tenant);
--   IX_Artifacts_Purge serves the purge (ExpiresAt where State <> 'Deleted'); IX_Artifacts_Tenant and IX_Artifacts_Run serve
--   the per-tenant and per-run quota sums and the "lowered retention" purge scan; IX_ConnectionTests_Tenant_RequestedAt serves
--   the per-tenant rolling-minute count, IX_ConnectionTests_Open the claim and the stale-claim sweep.
--
-- Idempotent: OBJECT_ID / COL_LENGTH / sys.indexes guards, CREATE OR ALTER TRIGGER, name-joined permission seeds, GRANT/DENY.
-- One DDL step per batch.

-- ===================================================================================================================
-- connectors.ConnectorDefinitions (D1)
-- ===================================================================================================================

IF OBJECT_ID(N'connectors.ConnectorDefinitions', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectorDefinitions (
        DefinitionId  UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ConnectorDefinitions PRIMARY KEY CONSTRAINT DF_ConnectorDefinitions_Id DEFAULT NEWID(),
        TenantId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectorDefinitions_Tenant REFERENCES tenancy.Tenants (TenantId),
        [Key]         NVARCHAR(64)     NOT NULL, -- ^[a-z][a-z0-9_.-]{1,63}$, unique per tenant
        EngineType    NVARCHAR(50)     NOT NULL, -- open code-family name, as on ConnectorRegistry (0044); the validator checks it is registered
        Provider      NVARCHAR(100)    NOT NULL, -- from the engine manifest's provider list, checked in code (C7)
        DisplayName   NVARCHAR(200)    NOT NULL,
        Description   NVARCHAR(2000)   NOT NULL CONSTRAINT DF_ConnectorDefinitions_Description DEFAULT N'',
        IconKey       NVARCHAR(50)     NOT NULL, -- a key from the server-side fixed list (C16); never a URL, SVG or data URI
        CreatedBy     UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectorDefinitions_CreatedBy REFERENCES tenancy.Users (UserId),
        CreatedAt     DATETIME2        NOT NULL CONSTRAINT DF_ConnectorDefinitions_CreatedAt DEFAULT SYSUTCDATETIME(),
        ArchivedAt    DATETIME2        NULL,
        ArchivedBy    UNIQUEIDENTIFIER NULL CONSTRAINT FK_ConnectorDefinitions_ArchivedBy REFERENCES tenancy.Users (UserId),
        CONSTRAINT UQ_ConnectorDefinitions_Tenant_Key UNIQUE (TenantId, [Key]),
        CONSTRAINT UQ_ConnectorDefinitions_Tenant_Id UNIQUE (TenantId, DefinitionId), -- target of the composite tenant FKs
        CONSTRAINT CK_ConnectorDefinitions_Key CHECK (
            LEN([Key]) BETWEEN 2 AND 64
            AND LEFT([Key], 1) COLLATE Latin1_General_BIN LIKE N'[a-z]'
            AND [Key] COLLATE Latin1_General_BIN NOT LIKE N'%[^-a-z0-9_.]%'), -- the hyphen leads the set so it is a literal, never a range
        CONSTRAINT CK_ConnectorDefinitions_DisplayName CHECK (LEN(DisplayName) BETWEEN 1 AND 200),
        CONSTRAINT CK_ConnectorDefinitions_IconKey CHECK (LEN(IconKey) BETWEEN 1 AND 50 AND IconKey COLLATE Latin1_General_BIN NOT LIKE N'%[^-a-z0-9]%'),
        CONSTRAINT CK_ConnectorDefinitions_Archive CHECK ((ArchivedAt IS NULL AND ArchivedBy IS NULL) OR (ArchivedAt IS NOT NULL AND ArchivedBy IS NOT NULL))
    );
END
GO

-- Identity of a definition never changes: tenant, key, engine, provider, creator. Engine and provider are frozen here so every
-- version of the definition shares them (C3 deviation, see header).
CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitions_IdentityImmutable
ON connectors.ConnectorDefinitions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(DefinitionId)
        THROW 50351, 'connectors.ConnectorDefinitions: the definition id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionId = d.DefinitionId
        WHERE EXISTS (
            SELECT d.TenantId, CONVERT(VARBINARY(MAX), d.[Key]), CONVERT(VARBINARY(MAX), d.EngineType), CONVERT(VARBINARY(MAX), d.Provider), d.CreatedBy, d.CreatedAt
            EXCEPT
            SELECT i.TenantId, CONVERT(VARBINARY(MAX), i.[Key]), CONVERT(VARBINARY(MAX), i.EngineType), CONVERT(VARBINARY(MAX), i.Provider), i.CreatedBy, i.CreatedAt))
        THROW 50351, 'connectors.ConnectorDefinitions: tenant, key, engine, provider and creator cannot change.', 1;
END;
GO

-- ===================================================================================================================
-- connectors.ConnectorDefinitionVersions (D1, C3, C4)
-- ===================================================================================================================

IF OBJECT_ID(N'connectors.ConnectorDefinitionVersions', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectorDefinitionVersions (
        DefinitionVersionId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ConnectorDefinitionVersions PRIMARY KEY CONSTRAINT DF_ConnectorDefinitionVersions_Id DEFAULT NEWID(),
        DefinitionId        UNIQUEIDENTIFIER NOT NULL,
        TenantId            UNIQUEIDENTIFIER NOT NULL, -- denormalised from the definition; the composite FK keeps it equal (a projection of ConnectorDefinitions.TenantId)
        VersionNumber       INT              NOT NULL,
        Status              NVARCHAR(20)     NOT NULL CONSTRAINT DF_ConnectorDefinitionVersions_Status DEFAULT N'Draft',
        ManifestJson        NVARCHAR(MAX)    NOT NULL,
        ManifestSha256      CHAR(64)         NULL,     -- lower-case hex; set at publish, re-checked by the Runner (C32)
        AuthoredBy          UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectorDefinitionVersions_AuthoredBy REFERENCES tenancy.Users (UserId), -- the LAST user to save the content
        AuthoredAt          DATETIME2        NOT NULL CONSTRAINT DF_ConnectorDefinitionVersions_AuthoredAt DEFAULT SYSUTCDATETIME(),
        PublishedBy         UNIQUEIDENTIFIER NULL CONSTRAINT FK_ConnectorDefinitionVersions_PublishedBy REFERENCES tenancy.Users (UserId),
        PublishedAt         DATETIME2        NULL,
        StatusChangedBy     UNIQUEIDENTIFIER NULL CONSTRAINT FK_ConnectorDefinitionVersions_StatusChangedBy REFERENCES tenancy.Users (UserId),
        StatusChangedAt     DATETIME2        NULL,
        [RowVersion]        ROWVERSION       NOT NULL,
        CONSTRAINT FK_ConnectorDefinitionVersions_Definition FOREIGN KEY (TenantId, DefinitionId) REFERENCES connectors.ConnectorDefinitions (TenantId, DefinitionId),
        CONSTRAINT UQ_ConnectorDefinitionVersions_Number UNIQUE (DefinitionId, VersionNumber),
        CONSTRAINT CK_ConnectorDefinitionVersions_VersionNumber CHECK (VersionNumber >= 1),
        CONSTRAINT CK_ConnectorDefinitionVersions_Status CHECK (Status IN (N'Draft', N'Published', N'Deprecated', N'Archived')),
        CONSTRAINT CK_ConnectorDefinitionVersions_Manifest CHECK (ISJSON(ManifestJson) = 1 AND DATALENGTH(ManifestJson) <= 1048576), -- 512 K characters
        CONSTRAINT CK_ConnectorDefinitionVersions_Sha CHECK (ManifestSha256 IS NULL OR ManifestSha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%'),
        CONSTRAINT CK_ConnectorDefinitionVersions_PublishFields CHECK (
            (Status = N'Draft'                       AND PublishedBy IS NULL     AND PublishedAt IS NULL)
         OR (Status IN (N'Published', N'Deprecated') AND PublishedBy IS NOT NULL AND PublishedAt IS NOT NULL AND ManifestSha256 IS NOT NULL)
         OR (Status = N'Archived'                    AND ((PublishedBy IS NULL AND PublishedAt IS NULL) OR (PublishedBy IS NOT NULL AND PublishedAt IS NOT NULL)))),
        CONSTRAINT CK_ConnectorDefinitionVersions_StatusChanged CHECK ((StatusChangedBy IS NULL AND StatusChangedAt IS NULL) OR (StatusChangedBy IS NOT NULL AND StatusChangedAt IS NOT NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ConnectorDefinitionVersions_OneDraft' AND object_id = OBJECT_ID(N'connectors.ConnectorDefinitionVersions'))
    CREATE UNIQUE INDEX UX_ConnectorDefinitionVersions_OneDraft ON connectors.ConnectorDefinitionVersions (DefinitionId) WHERE Status = N'Draft';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectorDefinitionVersions_Tenant_Status' AND object_id = OBJECT_ID(N'connectors.ConnectorDefinitionVersions'))
    CREATE INDEX IX_ConnectorDefinitionVersions_Tenant_Status ON connectors.ConnectorDefinitionVersions (TenantId, Status) INCLUDE (DefinitionId, VersionNumber);
GO

-- C3 and C4 in SQL. AFTER UPDATE, THROW aborts the batch and rolls the transaction back.
--   * a non-Draft row's content and audit columns never change;
--   * status only moves forward (Draft < Published < Deprecated < Archived); Draft -> Archived is allowed;
--   * while a Draft is published or deprecated its content and authorship cannot change in the same statement;
--   * the publisher is never the author (maker-checker).
-- String columns are compared as VARBINARY so case and trailing spaces count, and NULLs compare equal (EXCEPT).
CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitionVersions_Guard
ON connectors.ConnectorDefinitionVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(DefinitionVersionId)
        THROW 50357, 'connectors.ConnectorDefinitionVersions: the version id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE d.Status <> N'Draft'
          AND EXISTS (
            SELECT CONVERT(VARBINARY(MAX), d.ManifestJson), CONVERT(VARBINARY(MAX), d.ManifestSha256), d.VersionNumber, d.DefinitionId, d.TenantId, d.AuthoredBy, d.AuthoredAt, d.PublishedBy, d.PublishedAt
            EXCEPT
            SELECT CONVERT(VARBINARY(MAX), i.ManifestJson), CONVERT(VARBINARY(MAX), i.ManifestSha256), i.VersionNumber, i.DefinitionId, i.TenantId, i.AuthoredBy, i.AuthoredAt, i.PublishedBy, i.PublishedAt))
        THROW 50352, 'connectors.ConnectorDefinitionVersions: a Published or later version cannot change its content.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE (CASE d.Status WHEN N'Draft' THEN 0 WHEN N'Published' THEN 1 WHEN N'Deprecated' THEN 2 ELSE 3 END)
            > (CASE i.Status WHEN N'Draft' THEN 0 WHEN N'Published' THEN 1 WHEN N'Deprecated' THEN 2 ELSE 3 END))
        THROW 50353, 'connectors.ConnectorDefinitionVersions: the status can only move forward.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE d.Status = N'Draft' AND i.Status <> N'Draft'
          AND EXISTS (
            SELECT CONVERT(VARBINARY(MAX), d.ManifestJson), d.VersionNumber, d.DefinitionId, d.TenantId, d.AuthoredBy, d.AuthoredAt
            EXCEPT
            SELECT CONVERT(VARBINARY(MAX), i.ManifestJson), i.VersionNumber, i.DefinitionId, i.TenantId, i.AuthoredBy, i.AuthoredAt))
        THROW 50358, 'connectors.ConnectorDefinitionVersions: content cannot change while publishing.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE d.Status = N'Draft' AND i.Status IN (N'Published', N'Deprecated') AND i.PublishedBy = i.AuthoredBy)
        THROW 50354, 'connectors.ConnectorDefinitionVersions: the publisher cannot be the author of the version.', 1;
END;
GO

-- A version is born a Draft; publishing is an UPDATE that the guard above vets.
CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitionVersions_NotInsertedPublished
ON connectors.ConnectorDefinitionVersions
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i WHERE i.Status <> N'Draft')
        THROW 50355, 'connectors.ConnectorDefinitionVersions: a version must be inserted as a Draft.', 1;
END;
GO

CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitionVersions_NotDeletable
ON connectors.ConnectorDefinitionVersions
AFTER DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status <> N'Draft')
        THROW 50356, 'connectors.ConnectorDefinitionVersions: a Published or later version cannot be deleted.', 1;
END;
GO

-- ===================================================================================================================
-- connectors.Connections and connectors.ConnectionRevisions (D4, C18, C34)
-- ===================================================================================================================

IF OBJECT_ID(N'connectors.Connections', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.Connections (
        ConnectionId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Connections PRIMARY KEY CONSTRAINT DF_Connections_Id DEFAULT NEWID(),
        TenantId         UNIQUEIDENTIFIER NOT NULL,
        DefinitionId     UNIQUEIDENTIFIER NOT NULL,
        Name             NVARCHAR(200)    NOT NULL,
        Description      NVARCHAR(2000)   NOT NULL CONSTRAINT DF_Connections_Description DEFAULT N'',
        ActiveRevisionId UNIQUEIDENTIFIER NULL, -- the revision tools use; NULL = no Active revision yet (FK added after ConnectionRevisions exists)
        CreatedBy        UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_Connections_CreatedBy REFERENCES tenancy.Users (UserId),
        CreatedAt        DATETIME2        NOT NULL CONSTRAINT DF_Connections_CreatedAt DEFAULT SYSUTCDATETIME(),
        ArchivedAt       DATETIME2        NULL,
        ArchivedBy       UNIQUEIDENTIFIER NULL CONSTRAINT FK_Connections_ArchivedBy REFERENCES tenancy.Users (UserId),
        [RowVersion]     ROWVERSION       NOT NULL,
        CONSTRAINT FK_Connections_Definition FOREIGN KEY (TenantId, DefinitionId) REFERENCES connectors.ConnectorDefinitions (TenantId, DefinitionId),
        CONSTRAINT UQ_Connections_Tenant_Name UNIQUE (TenantId, Name),
        CONSTRAINT UQ_Connections_Tenant_Id UNIQUE (TenantId, ConnectionId), -- target of the composite tenant FKs
        CONSTRAINT CK_Connections_Name CHECK (LEN(Name) BETWEEN 1 AND 200),
        CONSTRAINT CK_Connections_Archive CHECK ((ArchivedAt IS NULL AND ArchivedBy IS NULL) OR (ArchivedAt IS NOT NULL AND ArchivedBy IS NOT NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Connections_Tenant_Definition' AND object_id = OBJECT_ID(N'connectors.Connections'))
    CREATE INDEX IX_Connections_Tenant_Definition ON connectors.Connections (TenantId, DefinitionId);
GO

IF OBJECT_ID(N'connectors.ConnectionRevisions', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectionRevisions (
        RevisionId           UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ConnectionRevisions PRIMARY KEY CONSTRAINT DF_ConnectionRevisions_Id DEFAULT NEWID(),
        ConnectionId         UNIQUEIDENTIFIER NOT NULL,
        TenantId             UNIQUEIDENTIFIER NOT NULL, -- projection of Connections.TenantId, kept equal by the composite FK
        RevisionNumber       INT              NOT NULL,
        Status               NVARCHAR(20)     NOT NULL CONSTRAINT DF_ConnectionRevisions_Status DEFAULT N'Draft',
        BaseUrl              NVARCHAR(2048)   NOT NULL, -- shape rules (C21) live in code; this table holds only what a writer cannot be trusted with
        ParametersJson       NVARCHAR(MAX)    NOT NULL CONSTRAINT DF_ConnectionRevisions_Parameters DEFAULT N'{}',
        CredentialTargetType NVARCHAR(50)     NULL, -- a pointer only, never a secret; both-or-neither with the scope
        CredentialScopeName  NVARCHAR(100)    NULL,
        MaxRecordsPerCall    INT              NOT NULL CONSTRAINT DF_ConnectionRevisions_MaxRecords DEFAULT 1000,
        AuthoredBy           UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectionRevisions_AuthoredBy REFERENCES tenancy.Users (UserId),
        AuthoredAt           DATETIME2        NOT NULL CONSTRAINT DF_ConnectionRevisions_AuthoredAt DEFAULT SYSUTCDATETIME(),
        ActivatedBy          UNIQUEIDENTIFIER NULL CONSTRAINT FK_ConnectionRevisions_ActivatedBy REFERENCES tenancy.Users (UserId),
        ActivatedAt          DATETIME2        NULL,
        [RowVersion]         ROWVERSION       NOT NULL,
        CONSTRAINT FK_ConnectionRevisions_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT UQ_ConnectionRevisions_Number UNIQUE (ConnectionId, RevisionNumber),
        CONSTRAINT UQ_ConnectionRevisions_Connection_Id UNIQUE (ConnectionId, RevisionId), -- target of Connections.ActiveRevisionId and ConnectionTests
        CONSTRAINT CK_ConnectionRevisions_Number CHECK (RevisionNumber >= 1),
        CONSTRAINT CK_ConnectionRevisions_Status CHECK (Status IN (N'Draft', N'Active', N'Superseded', N'Discarded')),
        CONSTRAINT CK_ConnectionRevisions_BaseUrl CHECK (LEN(BaseUrl) BETWEEN 1 AND 2048),
        CONSTRAINT CK_ConnectionRevisions_Parameters CHECK (ISJSON(ParametersJson) = 1 AND DATALENGTH(ParametersJson) <= 2000000),
        CONSTRAINT CK_ConnectionRevisions_CredentialPair CHECK (
            (CredentialTargetType IS NULL AND CredentialScopeName IS NULL)
         OR (CredentialTargetType IS NOT NULL AND CredentialScopeName IS NOT NULL)),
        CONSTRAINT CK_ConnectionRevisions_MaxRecords CHECK (MaxRecordsPerCall BETWEEN 1 AND 1000), -- C34: the 1,000-record hard cap
        CONSTRAINT CK_ConnectionRevisions_ActivationFields CHECK (
            (Status IN (N'Draft', N'Discarded')   AND ActivatedBy IS NULL     AND ActivatedAt IS NULL)
         OR (Status IN (N'Active', N'Superseded') AND ActivatedBy IS NOT NULL AND ActivatedAt IS NOT NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ConnectionRevisions_OneDraft' AND object_id = OBJECT_ID(N'connectors.ConnectionRevisions'))
    CREATE UNIQUE INDEX UX_ConnectionRevisions_OneDraft ON connectors.ConnectionRevisions (ConnectionId) WHERE Status = N'Draft';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ConnectionRevisions_OneActive' AND object_id = OBJECT_ID(N'connectors.ConnectionRevisions'))
    CREATE UNIQUE INDEX UX_ConnectionRevisions_OneActive ON connectors.ConnectionRevisions (ConnectionId) WHERE Status = N'Active';
GO

-- The pointer to the Active revision: composite so the revision must belong to this connection (MATCH SIMPLE: NULL skips the check).
IF OBJECT_ID(N'connectors.FK_Connections_ActiveRevision', N'F') IS NULL
    ALTER TABLE connectors.Connections ADD CONSTRAINT FK_Connections_ActiveRevision
        FOREIGN KEY (ConnectionId, ActiveRevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId);
GO

-- Connection identity never changes (tenant, definition, creator); the pointer may only name an Active revision.
CREATE OR ALTER TRIGGER connectors.TR_Connections_Guard
ON connectors.Connections
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(ConnectionId) AND EXISTS (SELECT 1 FROM deleted)
        THROW 50361, 'connectors.Connections: the connection id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.ConnectionId = d.ConnectionId
        WHERE EXISTS (SELECT d.TenantId, d.DefinitionId, d.CreatedBy, d.CreatedAt EXCEPT SELECT i.TenantId, i.DefinitionId, i.CreatedBy, i.CreatedAt))
        THROW 50361, 'connectors.Connections: tenant, definition and creator cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        WHERE i.ActiveRevisionId IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM connectors.ConnectionRevisions r WHERE r.RevisionId = i.ActiveRevisionId AND r.ConnectionId = i.ConnectionId AND r.Status = N'Active'))
        THROW 50362, 'connectors.Connections: ActiveRevisionId must name an Active revision of this connection.', 1;
END;
GO

-- C18 in SQL. Allowed status moves: Draft -> Active, Draft -> Discarded, Active -> Superseded. Everything else is refused.
--   * an Active, Superseded or Discarded row changes in no column except Active -> Superseded (Status only);
--   * activating a Draft changes only Status, ActivatedBy and ActivatedAt (content is what the checker reviewed);
--   * the activator is never the author.
CREATE OR ALTER TRIGGER connectors.TR_ConnectionRevisions_Guard
ON connectors.ConnectionRevisions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(RevisionId)
        THROW 50369, 'connectors.ConnectionRevisions: the revision id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status <> i.Status
          AND NOT ((d.Status = N'Draft' AND i.Status IN (N'Active', N'Discarded')) OR (d.Status = N'Active' AND i.Status = N'Superseded')))
        THROW 50364, 'connectors.ConnectionRevisions: illegal status transition.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status <> N'Draft'
          AND EXISTS (
            SELECT d.ConnectionId, d.TenantId, d.RevisionNumber, CONVERT(VARBINARY(MAX), d.BaseUrl), CONVERT(VARBINARY(MAX), d.ParametersJson),
                   CONVERT(VARBINARY(MAX), d.CredentialTargetType), CONVERT(VARBINARY(MAX), d.CredentialScopeName), d.MaxRecordsPerCall,
                   d.AuthoredBy, d.AuthoredAt, d.ActivatedBy, d.ActivatedAt
            EXCEPT
            SELECT i.ConnectionId, i.TenantId, i.RevisionNumber, CONVERT(VARBINARY(MAX), i.BaseUrl), CONVERT(VARBINARY(MAX), i.ParametersJson),
                   CONVERT(VARBINARY(MAX), i.CredentialTargetType), CONVERT(VARBINARY(MAX), i.CredentialScopeName), i.MaxRecordsPerCall,
                   i.AuthoredBy, i.AuthoredAt, i.ActivatedBy, i.ActivatedAt))
        THROW 50363, 'connectors.ConnectionRevisions: an Active, Superseded or Discarded revision is immutable.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status = N'Draft' AND i.Status = N'Active'
          AND EXISTS (
            SELECT d.ConnectionId, d.TenantId, d.RevisionNumber, CONVERT(VARBINARY(MAX), d.BaseUrl), CONVERT(VARBINARY(MAX), d.ParametersJson),
                   CONVERT(VARBINARY(MAX), d.CredentialTargetType), CONVERT(VARBINARY(MAX), d.CredentialScopeName), d.MaxRecordsPerCall, d.AuthoredBy, d.AuthoredAt
            EXCEPT
            SELECT i.ConnectionId, i.TenantId, i.RevisionNumber, CONVERT(VARBINARY(MAX), i.BaseUrl), CONVERT(VARBINARY(MAX), i.ParametersJson),
                   CONVERT(VARBINARY(MAX), i.CredentialTargetType), CONVERT(VARBINARY(MAX), i.CredentialScopeName), i.MaxRecordsPerCall, i.AuthoredBy, i.AuthoredAt))
        THROW 50366, 'connectors.ConnectionRevisions: content cannot change while activating.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status = N'Draft' AND i.Status = N'Active' AND i.ActivatedBy = i.AuthoredBy)
        THROW 50365, 'connectors.ConnectionRevisions: the activator cannot be the author of the revision.', 1;
END;
GO

CREATE OR ALTER TRIGGER connectors.TR_ConnectionRevisions_NotInsertedActive
ON connectors.ConnectionRevisions
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i WHERE i.Status <> N'Draft')
        THROW 50367, 'connectors.ConnectionRevisions: a revision must be inserted as a Draft.', 1;
END;
GO

CREATE OR ALTER TRIGGER connectors.TR_ConnectionRevisions_NotDeletable
ON connectors.ConnectionRevisions
AFTER DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status <> N'Draft')
        THROW 50368, 'connectors.ConnectionRevisions: an Active, Superseded or Discarded revision cannot be deleted.', 1;
END;
GO

-- ===================================================================================================================
-- connectors.ConnectionTests (D11, C28, C29). Ids, status and a generic result code only: nothing a probe saw is stored.
-- ===================================================================================================================

IF OBJECT_ID(N'connectors.ConnectionTests', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectionTests (
        TestId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ConnectionTests PRIMARY KEY CONSTRAINT DF_ConnectionTests_Id DEFAULT NEWID(),
        TenantId      UNIQUEIDENTIFIER NOT NULL,
        ConnectionId  UNIQUEIDENTIFIER NOT NULL,
        RevisionId    UNIQUEIDENTIFIER NOT NULL, -- a Draft or Active revision, so a checker can test before activating
        RequestedBy   UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectionTests_RequestedBy REFERENCES tenancy.Users (UserId),
        RequestedAt   DATETIME2        NOT NULL CONSTRAINT DF_ConnectionTests_RequestedAt DEFAULT SYSUTCDATETIME(),
        Status        NVARCHAR(20)     NOT NULL CONSTRAINT DF_ConnectionTests_Status DEFAULT N'Pending',
        ClaimedAt     DATETIME2        NULL, -- claim time: a claim older than 2 minutes becomes Expired (C29)
        ClaimedBy     NVARCHAR(100)    NULL, -- Runner instance identifier
        CompletedAt   DATETIME2        NULL,
        ResultCode    NVARCHAR(30)     NULL,
        HttpStatus    INT              NULL,
        ElapsedMs     INT              NULL,
        CONSTRAINT FK_ConnectionTests_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT FK_ConnectionTests_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId),
        CONSTRAINT CK_ConnectionTests_Status CHECK (Status IN (N'Pending', N'Running', N'Completed', N'Expired')),
        CONSTRAINT CK_ConnectionTests_ResultCode CHECK (ResultCode IS NULL OR ResultCode IN (
            N'OK', N'HOST_NOT_ALLOWED', N'PRIVATE_ADDRESS', N'DNS_FAILED', N'CONNECT_FAILED', N'TLS_FAILED', N'TIMEOUT', N'HTTP_STATUS', N'REDIRECT_NOT_FOLLOWED')),
        CONSTRAINT CK_ConnectionTests_HttpStatus CHECK (HttpStatus IS NULL OR HttpStatus BETWEEN 100 AND 599),
        CONSTRAINT CK_ConnectionTests_Elapsed CHECK (ElapsedMs IS NULL OR ElapsedMs >= 0),
        CONSTRAINT CK_ConnectionTests_StatusFields CHECK (
            (Status = N'Pending'   AND ClaimedAt IS NULL     AND CompletedAt IS NULL     AND ResultCode IS NULL)
         OR (Status = N'Running'   AND ClaimedAt IS NOT NULL AND CompletedAt IS NULL     AND ResultCode IS NULL)
         OR (Status = N'Completed' AND ClaimedAt IS NOT NULL AND CompletedAt IS NOT NULL AND ResultCode IS NOT NULL)
         OR (Status = N'Expired'   AND CompletedAt IS NOT NULL AND ResultCode IS NULL))
    );
END
GO

-- One open (Pending or Running) test per connection (C29).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ConnectionTests_OneOpen' AND object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    CREATE UNIQUE INDEX UX_ConnectionTests_OneOpen ON connectors.ConnectionTests (ConnectionId) WHERE Status IN (N'Pending', N'Running');
GO

-- Per-tenant rolling-minute request count (429 at the 11th) and the 30-day retention delete.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectionTests_Tenant_RequestedAt' AND object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    CREATE INDEX IX_ConnectionTests_Tenant_RequestedAt ON connectors.ConnectionTests (TenantId, RequestedAt);
GO

-- Runner claim (UPDLOCK, READPAST on Pending oldest first) and the stale-claim sweep (Running by ClaimedAt).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectionTests_Open' AND object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    CREATE INDEX IX_ConnectionTests_Open ON connectors.ConnectionTests (Status, RequestedAt) INCLUDE (ClaimedAt) WHERE Status IN (N'Pending', N'Running');
GO

-- Covers the composite FK to ConnectionRevisions on the child side (revision lookups, delete checks).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectionTests_Revision' AND object_id = OBJECT_ID(N'connectors.ConnectionTests'))
    CREATE INDEX IX_ConnectionTests_Revision ON connectors.ConnectionTests (ConnectionId, RevisionId);
GO

-- ===================================================================================================================
-- agents.ToolVersions: definition-backed tools (D5, C24, C25, C26, C34)
-- ===================================================================================================================

IF COL_LENGTH('agents.ToolVersions', 'ConnectorDefinitionVersionId') IS NULL
    ALTER TABLE agents.ToolVersions ADD ConnectorDefinitionVersionId UNIQUEIDENTIFIER NULL;
GO

IF COL_LENGTH('agents.ToolVersions', 'ConnectionId') IS NULL
    ALTER TABLE agents.ToolVersions ADD ConnectionId UNIQUEIDENTIFIER NULL;
GO

IF COL_LENGTH('agents.ToolVersions', 'DefinitionOperationKey') IS NULL
    ALTER TABLE agents.ToolVersions ADD DefinitionOperationKey NVARCHAR(64) NULL;
GO

IF COL_LENGTH('agents.ToolVersions', 'MaxRecordsPerCall') IS NULL
    ALTER TABLE agents.ToolVersions ADD MaxRecordsPerCall INT NULL;
GO

-- S5 / C30: tool-fixed parameter values (a JSON object, NULL = none), set through the tool draft and frozen at publish by the immutability trigger.
IF COL_LENGTH('agents.ToolVersions', 'FixedParametersJson') IS NULL
    ALTER TABLE agents.ToolVersions ADD FixedParametersJson NVARCHAR(MAX) NULL;
GO

IF OBJECT_ID(N'agents.CK_ToolVersions_FixedParameters', N'C') IS NULL
    ALTER TABLE agents.ToolVersions WITH CHECK ADD CONSTRAINT CK_ToolVersions_FixedParameters CHECK (
        FixedParametersJson IS NULL
     OR (ISJSON(FixedParametersJson) = 1 AND LEFT(LTRIM(FixedParametersJson), 1) = N'{' AND LEN(FixedParametersJson) <= 8192 AND ConnectionId IS NOT NULL));
GO

IF OBJECT_ID(N'agents.FK_ToolVersions_DefinitionVersion', N'F') IS NULL
    ALTER TABLE agents.ToolVersions ADD CONSTRAINT FK_ToolVersions_DefinitionVersion
        FOREIGN KEY (ConnectorDefinitionVersionId) REFERENCES connectors.ConnectorDefinitionVersions (DefinitionVersionId);
GO

IF OBJECT_ID(N'agents.FK_ToolVersions_Connection', N'F') IS NULL
    ALTER TABLE agents.ToolVersions ADD CONSTRAINT FK_ToolVersions_Connection
        FOREIGN KEY (ConnectionId) REFERENCES connectors.Connections (ConnectionId);
GO

-- C25, exactly D5: a definition tool carries all three columns, the 'definition' operation, ReadOnly and an empty
-- OperationConfigJson (so no URL can ride in it); anything else carries none and must not name 'definition' in any case
-- (the FK to ConnectorOperations is case-insensitive, so a case variant must not slip through as a legacy tool).
IF OBJECT_ID(N'agents.CK_ToolVersions_DefinitionBinding', N'C') IS NULL
    ALTER TABLE agents.ToolVersions WITH CHECK ADD CONSTRAINT CK_ToolVersions_DefinitionBinding CHECK (
        (ConnectorDefinitionVersionId IS NULL AND ConnectionId IS NULL AND DefinitionOperationKey IS NULL
            AND (ConnectorOperationKey IS NULL OR ConnectorOperationKey COLLATE Latin1_General_CI_AS <> N'definition'))
     OR (ConnectorDefinitionVersionId IS NOT NULL AND ConnectionId IS NOT NULL AND DefinitionOperationKey IS NOT NULL
            AND ConnectorOperationKey IS NOT NULL -- an explicit NULL test: NULL = 'definition' is UNKNOWN, which a CHECK would let through
            AND ConnectorOperationKey COLLATE Latin1_General_BIN = N'definition'
            AND SideEffect = N'ReadOnly'
            AND OperationConfigJson = N'{}'));
GO

IF OBJECT_ID(N'agents.CK_ToolVersions_DefinitionOperationKey', N'C') IS NULL
    ALTER TABLE agents.ToolVersions WITH CHECK ADD CONSTRAINT CK_ToolVersions_DefinitionOperationKey CHECK (
        DefinitionOperationKey IS NULL
     OR (LEN(DefinitionOperationKey) BETWEEN 1 AND 64
         AND LEFT(DefinitionOperationKey, 1) COLLATE Latin1_General_BIN LIKE N'[a-z]'
         AND DefinitionOperationKey COLLATE Latin1_General_BIN NOT LIKE N'%[^a-z0-9_]%'));
GO

-- C34: the tool-level record cap (NULL = none), allowed only on a definition-backed tool.
IF OBJECT_ID(N'agents.CK_ToolVersions_MaxRecords', N'C') IS NULL
    ALTER TABLE agents.ToolVersions WITH CHECK ADD CONSTRAINT CK_ToolVersions_MaxRecords CHECK (
        MaxRecordsPerCall IS NULL OR (MaxRecordsPerCall BETWEEN 1 AND 1000 AND ConnectionId IS NOT NULL));
GO

-- Child-side indexes for the two new FKs (usage lookups "which tools use this connection / version", delete checks).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ToolVersions_DefinitionVersion' AND object_id = OBJECT_ID(N'agents.ToolVersions'))
    CREATE INDEX IX_ToolVersions_DefinitionVersion ON agents.ToolVersions (ConnectorDefinitionVersionId) WHERE ConnectorDefinitionVersionId IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ToolVersions_Connection' AND object_id = OBJECT_ID(N'agents.ToolVersions'))
    CREATE INDEX IX_ToolVersions_Connection ON agents.ToolVersions (ConnectionId) WHERE ConnectionId IS NOT NULL;
GO

-- 0044 body verbatim, plus the new columns (null-safe, binary for the key) in the publish-time content comparison. A
-- Published row is already refused by ANY update (50331), so the three columns and the tool cap are frozen at publish.
ALTER TRIGGER agents.TR_ToolVersions_PublishedImmutable
ON agents.ToolVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status = 'Published')
        THROW 50331, 'agents.ToolVersions: a Published version is immutable.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.ToolVersionId = i.ToolVersionId
        WHERE i.Status = 'Published'
          AND (d.ToolId <> i.ToolId
            OR d.VersionNumber <> i.VersionNumber
            OR d.ConnectorType COLLATE Latin1_General_BIN2 <> i.ConnectorType COLLATE Latin1_General_BIN2 OR DATALENGTH(d.ConnectorType) <> DATALENGTH(i.ConnectorType)
            OR (d.ConnectorOperationKey IS NULL AND i.ConnectorOperationKey IS NOT NULL)
            OR (d.ConnectorOperationKey IS NOT NULL AND i.ConnectorOperationKey IS NULL)
            OR d.ConnectorOperationKey COLLATE Latin1_General_BIN2 <> i.ConnectorOperationKey COLLATE Latin1_General_BIN2 OR DATALENGTH(d.ConnectorOperationKey) <> DATALENGTH(i.ConnectorOperationKey)
            OR d.OperationConfigJson COLLATE Latin1_General_BIN2 <> i.OperationConfigJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.OperationConfigJson) <> DATALENGTH(i.OperationConfigJson)
            OR d.InputSchemaJson COLLATE Latin1_General_BIN2 <> i.InputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.InputSchemaJson) <> DATALENGTH(i.InputSchemaJson)
            OR d.SideEffect COLLATE Latin1_General_BIN2 <> i.SideEffect COLLATE Latin1_General_BIN2 OR DATALENGTH(d.SideEffect) <> DATALENGTH(i.SideEffect)
            OR (d.CredentialTargetType IS NULL AND i.CredentialTargetType IS NOT NULL)
            OR (d.CredentialTargetType IS NOT NULL AND i.CredentialTargetType IS NULL)
            OR d.CredentialTargetType COLLATE Latin1_General_BIN2 <> i.CredentialTargetType COLLATE Latin1_General_BIN2 OR DATALENGTH(d.CredentialTargetType) <> DATALENGTH(i.CredentialTargetType)
            OR (d.CredentialScopeName IS NULL AND i.CredentialScopeName IS NOT NULL)
            OR (d.CredentialScopeName IS NOT NULL AND i.CredentialScopeName IS NULL)
            OR d.CredentialScopeName COLLATE Latin1_General_BIN2 <> i.CredentialScopeName COLLATE Latin1_General_BIN2 OR DATALENGTH(d.CredentialScopeName) <> DATALENGTH(i.CredentialScopeName)
            OR d.AuthoredBy <> i.AuthoredBy
            OR EXISTS (
                SELECT d.ConnectorDefinitionVersionId, d.ConnectionId, CONVERT(VARBINARY(MAX), d.DefinitionOperationKey), d.MaxRecordsPerCall, CONVERT(VARBINARY(MAX), d.FixedParametersJson)
                EXCEPT
                SELECT i.ConnectorDefinitionVersionId, i.ConnectionId, CONVERT(VARBINARY(MAX), i.DefinitionOperationKey), i.MaxRecordsPerCall, CONVERT(VARBINARY(MAX), i.FixedParametersJson))))
        THROW 50332, 'agents.ToolVersions: content cannot change while publishing.', 1;
END;
GO

-- C24 and C26 in SQL. For every inserted or updated row that pins a definition (ConnectionId set):
--   * the definition version and the connection belong to the tool's tenant (agents.Tools.TenantId)   -> 50371
--   * the connection's definition is the version's definition                                        -> 50372
--   * a NEW or CHANGED pin names a Published version (Deprecated stays runnable for existing pins)   -> 50373
-- Rows with no pin are skipped, so legacy tools are unaffected.
CREATE OR ALTER TRIGGER agents.TR_ToolVersions_DefinitionPinGuard
ON agents.ToolVersions
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.Tools t ON t.ToolId = i.ToolId
        LEFT JOIN connectors.ConnectorDefinitionVersions dv ON dv.DefinitionVersionId = i.ConnectorDefinitionVersionId
        LEFT JOIN connectors.Connections c ON c.ConnectionId = i.ConnectionId
        WHERE i.ConnectionId IS NOT NULL
          AND (dv.TenantId <> t.TenantId OR c.TenantId <> t.TenantId))
        THROW 50371, 'agents.ToolVersions: the definition version and the connection must belong to the tool''s tenant.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ConnectorDefinitionVersions dv ON dv.DefinitionVersionId = i.ConnectorDefinitionVersionId
        INNER JOIN connectors.Connections c ON c.ConnectionId = i.ConnectionId
        WHERE c.DefinitionId <> dv.DefinitionId)
        THROW 50372, 'agents.ToolVersions: the connection belongs to a different definition than the pinned version.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ConnectorDefinitionVersions dv ON dv.DefinitionVersionId = i.ConnectorDefinitionVersionId
        LEFT JOIN deleted d ON d.ToolVersionId = i.ToolVersionId
        WHERE i.ConnectionId IS NOT NULL
          AND dv.Status <> N'Published'
          AND (d.ToolVersionId IS NULL
               OR EXISTS (SELECT d.ConnectorDefinitionVersionId, d.ConnectionId, CONVERT(VARBINARY(MAX), d.DefinitionOperationKey)
                          EXCEPT
                          SELECT i.ConnectorDefinitionVersionId, i.ConnectionId, CONVERT(VARBINARY(MAX), i.DefinitionOperationKey))))
        THROW 50373, 'agents.ToolVersions: a new or changed pin must name a Published definition version.', 1;
END;
GO

-- ===================================================================================================================
-- artifacts schema (D8, C39, C41, C48, C50)
-- ===================================================================================================================

IF SCHEMA_ID(N'artifacts') IS NULL
    EXEC (N'CREATE SCHEMA artifacts');
GO

IF OBJECT_ID(N'artifacts.Artifacts', N'U') IS NULL
BEGIN
    CREATE TABLE artifacts.Artifacts (
        ArtifactId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Artifacts PRIMARY KEY CONSTRAINT DF_Artifacts_Id DEFAULT NEWID(),
        TenantId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_Artifacts_Tenant REFERENCES tenancy.Tenants (TenantId),
        ProjectId        UNIQUEIDENTIFIER NULL CONSTRAINT FK_Artifacts_Project REFERENCES projects.Projects (ProjectId), -- NULL = project-less run
        RunId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_Artifacts_Run REFERENCES execution.RunHistory (RunId),
        NodeKey          UNIQUEIDENTIFIER NOT NULL, -- NodeKey.FromNodeId(nodeId), never the raw node id (C37)
        ToolVersionId    UNIQUEIDENTIFIER NULL CONSTRAINT FK_Artifacts_ToolVersion REFERENCES agents.ToolVersions (ToolVersionId),
        State            NVARCHAR(20)     NOT NULL CONSTRAINT DF_Artifacts_State DEFAULT N'Pending',
        ContentType      NVARCHAR(100)    NOT NULL CONSTRAINT DF_Artifacts_ContentType DEFAULT N'application/json',
        SizeBytes        BIGINT           NOT NULL, -- PLAINTEXT bytes (the 16 MiB per-artifact and per-run/tenant quotas count plaintext)
        RecordCount      INT              NOT NULL,
        CiphertextSha256 CHAR(64)         NULL, -- set when Committed
        KekId            NVARCHAR(100)    NULL, -- envelope encryption (Q5); NULL only while Pending (or a Pending row later Deleted)
        WrappedDek       VARBINARY(128)   NULL,
        DekNonce         VARBINARY(12)    NULL,
        ContentNonce     VARBINARY(12)    NULL,
        CreatedAt        DATETIME2        NOT NULL CONSTRAINT DF_Artifacts_CreatedAt DEFAULT SYSUTCDATETIME(),
        ExpiresAt        DATETIME2        NOT NULL,
        DeletedAt        DATETIME2        NULL,
        CONSTRAINT UQ_Artifacts_Tenant_Id UNIQUE (TenantId, ArtifactId), -- target of the access log's composite FK
        CONSTRAINT CK_Artifacts_State CHECK (State IN (N'Pending', N'Committed', N'Deleted')),
        CONSTRAINT CK_Artifacts_ContentType CHECK (ContentType = N'application/json'),
        CONSTRAINT CK_Artifacts_Size CHECK (SizeBytes BETWEEN 0 AND 16777216),
        CONSTRAINT CK_Artifacts_RecordCount CHECK (RecordCount BETWEEN 0 AND 1000), -- C34 hard cap
        CONSTRAINT CK_Artifacts_Expiry CHECK (ExpiresAt >= CreatedAt),
        CONSTRAINT CK_Artifacts_Sha CHECK (CiphertextSha256 IS NULL OR (LEN(CiphertextSha256) = 64 AND CiphertextSha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%')),
        CONSTRAINT CK_Artifacts_NonceSizes CHECK ((DekNonce IS NULL OR DATALENGTH(DekNonce) = 12) AND (ContentNonce IS NULL OR DATALENGTH(ContentNonce) = 12)),
        CONSTRAINT CK_Artifacts_DeletedAt CHECK ((State = N'Deleted' AND DeletedAt IS NOT NULL) OR (State <> N'Deleted' AND DeletedAt IS NULL)),
        CONSTRAINT CK_Artifacts_CommittedHasCrypto CHECK (
            State <> N'Committed'
         OR (KekId IS NOT NULL AND WrappedDek IS NOT NULL AND DekNonce IS NOT NULL AND ContentNonce IS NOT NULL AND CiphertextSha256 IS NOT NULL))
    );
END
GO

-- Purge (C50): rows past ExpiresAt, and stale Pending rows, that are not yet Deleted.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_Purge' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
    CREATE INDEX IX_Artifacts_Purge ON artifacts.Artifacts (ExpiresAt) INCLUDE (State, TenantId, CreatedAt) WHERE State <> N'Deleted';
GO

-- Per-tenant quota sum (C41) and the "lowered retention applies to existing artifacts" scan (CreatedAt + RetentionDays).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_Tenant' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
    CREATE INDEX IX_Artifacts_Tenant ON artifacts.Artifacts (TenantId, CreatedAt) INCLUDE (SizeBytes, State) WHERE State <> N'Deleted';
GO

-- Per-run count and byte quota (C41) and the run-scoped lookups of read_artifact (C42).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_Run' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
    CREATE INDEX IX_Artifacts_Run ON artifacts.Artifacts (RunId) INCLUDE (SizeBytes, State) WHERE State <> N'Deleted';
GO

-- Child-side index for the ToolVersions FK (deleting a Draft tool version checks for artifacts).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_ToolVersion' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
    CREATE INDEX IX_Artifacts_ToolVersion ON artifacts.Artifacts (ToolVersionId) WHERE ToolVersionId IS NOT NULL;
GO

-- Tenancy, identity and state rules in SQL (C2, C37, C39):
--   * run, project and tool version belong to the artifact's tenant                                  -> 50381 (insert and update)
--   * ids, node key, tool version, creation time, size and record count never change; ciphertext
--     hash and content nonce never change once the row has left Pending (the rewrap CLI may change
--     KekId, WrappedDek and DekNonce, so those stay editable)                                         -> 50382
--   * state only moves forward: Pending -> Committed -> Deleted, or Pending -> Deleted               -> 50383
CREATE OR ALTER TRIGGER artifacts.TR_Artifacts_Guard
ON artifacts.Artifacts
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted) AND UPDATE(ArtifactId)
        THROW 50382, 'artifacts.Artifacts: the artifact id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        LEFT JOIN execution.RunHistory r ON r.RunId = i.RunId
        LEFT JOIN projects.Projects p ON p.ProjectId = i.ProjectId
        LEFT JOIN agents.ToolVersions tv ON tv.ToolVersionId = i.ToolVersionId
        LEFT JOIN agents.Tools t ON t.ToolId = tv.ToolId
        WHERE r.TenantId <> i.TenantId
           OR (i.ProjectId IS NOT NULL AND p.TenantId <> i.TenantId)
           OR (i.ToolVersionId IS NOT NULL AND t.TenantId <> i.TenantId))
        THROW 50381, 'artifacts.Artifacts: the run, project and tool version must belong to the artifact''s tenant.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.ArtifactId = d.ArtifactId
        WHERE EXISTS (
            SELECT d.TenantId, d.ProjectId, d.RunId, d.NodeKey, d.ToolVersionId, d.CreatedAt, d.SizeBytes, d.RecordCount, CONVERT(VARBINARY(MAX), d.ContentType)
            EXCEPT
            SELECT i.TenantId, i.ProjectId, i.RunId, i.NodeKey, i.ToolVersionId, i.CreatedAt, i.SizeBytes, i.RecordCount, CONVERT(VARBINARY(MAX), i.ContentType))
          OR (d.State <> N'Pending'
              AND EXISTS (SELECT CONVERT(VARBINARY(MAX), d.CiphertextSha256), d.ContentNonce EXCEPT SELECT CONVERT(VARBINARY(MAX), i.CiphertextSha256), i.ContentNonce)))
        THROW 50382, 'artifacts.Artifacts: identity and committed content cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.ArtifactId = d.ArtifactId
        WHERE (CASE d.State WHEN N'Pending' THEN 0 WHEN N'Committed' THEN 1 ELSE 2 END)
            > (CASE i.State WHEN N'Pending' THEN 0 WHEN N'Committed' THEN 1 ELSE 2 END))
        THROW 50383, 'artifacts.Artifacts: the state can only move forward.', 1;
END;
GO

IF OBJECT_ID(N'artifacts.TenantArtifactSettings', N'U') IS NULL
BEGIN
    CREATE TABLE artifacts.TenantArtifactSettings (
        TenantId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TenantArtifactSettings PRIMARY KEY
                            CONSTRAINT FK_TenantArtifactSettings_Tenant REFERENCES tenancy.Tenants (TenantId),
        RetentionDays   INT              NOT NULL CONSTRAINT CK_TenantArtifactSettings_Retention CHECK (RetentionDays BETWEEN 1 AND 365), -- no row = 30 days, applied in code
        UpdatedAt       DATETIME2        NOT NULL CONSTRAINT DF_TenantArtifactSettings_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId UNIQUEIDENTIFIER NULL CONSTRAINT FK_TenantArtifactSettings_User REFERENCES tenancy.Users (UserId)
    );
END
GO

IF OBJECT_ID(N'artifacts.ArtifactAccessLog', N'U') IS NULL
BEGIN
    CREATE TABLE artifacts.ArtifactAccessLog (
        LogId       BIGINT           IDENTITY(1, 1) NOT NULL CONSTRAINT PK_ArtifactAccessLog PRIMARY KEY,
        ArtifactId  UNIQUEIDENTIFIER NOT NULL,
        TenantId    UNIQUEIDENTIFIER NOT NULL,
        UserId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ArtifactAccessLog_User REFERENCES tenancy.Users (UserId),
        [At]        DATETIME2        NOT NULL CONSTRAINT DF_ArtifactAccessLog_At DEFAULT SYSUTCDATETIME(),
        Outcome     NVARCHAR(20)     NOT NULL,
        CONSTRAINT FK_ArtifactAccessLog_Artifact FOREIGN KEY (TenantId, ArtifactId) REFERENCES artifacts.Artifacts (TenantId, ArtifactId),
        CONSTRAINT CK_ArtifactAccessLog_Outcome CHECK (Outcome IN (N'Granted', N'Denied', N'IntegrityFailed', N'Unavailable'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ArtifactAccessLog_Artifact' AND object_id = OBJECT_ID(N'artifacts.ArtifactAccessLog'))
    CREATE INDEX IX_ArtifactAccessLog_Artifact ON artifacts.ArtifactAccessLog (TenantId, ArtifactId, [At]);
GO

-- ===================================================================================================================
-- Permissions (C6, D10), seeded the way 0034 seeds tools.publish: roles joined by name, permissions by code.
-- ===================================================================================================================

INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('connectors.manage'), ('connectors.publish'), ('artifacts.download')) AS v (Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
INNER JOIN (VALUES
    ('Admin',         'connectors.manage'),
    ('Admin',         'connectors.publish'),
    ('Admin',         'artifacts.download'),
    ('Project Owner', 'artifacts.download'),
    ('Author',        'artifacts.download')
) AS m (RoleName, PermissionCode) ON m.RoleName = r.Name
INNER JOIN tenancy.Permissions p ON p.Code = m.PermissionCode
WHERE NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO

-- ===================================================================================================================
-- Grants and the N9 restriction roles (C40, C48)
-- ===================================================================================================================

IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
    GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::artifacts TO app_role;
GO

-- Audit rows are append-only for the shared role (C48). DENY overrides the schema grant.
IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
    DENY UPDATE, DELETE ON artifacts.ArtifactAccessLog TO app_role;
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NULL
    CREATE ROLE platform_api_restrictions;
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NULL
    CREATE ROLE runner_restrictions;
GO

-- The Platform API login joins this role (and stays in app_role): no catalog writes, no artifact metadata writes, and no
-- writing the Runner-owned result columns of a connection test. It keeps INSERT on ConnectionTests (the request row) and on
-- ArtifactAccessLog (the download audit) and write access to TenantArtifactSettings (the Admin retention setting).
DENY INSERT, UPDATE, DELETE ON connectors.ConnectorRegistry     TO platform_api_restrictions;
DENY INSERT, UPDATE, DELETE ON connectors.ConnectorCapabilities TO platform_api_restrictions;
DENY INSERT, UPDATE, DELETE ON connectors.ConnectorOperations   TO platform_api_restrictions;
DENY INSERT, UPDATE, DELETE ON artifacts.Artifacts              TO platform_api_restrictions;
DENY UPDATE ON connectors.ConnectionTests (Status, ClaimedAt, ClaimedBy, CompletedAt, ResultCode, HttpStatus, ElapsedMs) TO platform_api_restrictions;
GO

-- The Runner login joins this role (and stays in app_role): it cannot publish definitions, activate revisions, edit
-- connections, change retention, or request a test (it only claims and completes them). It keeps catalog and artifact writes.
DENY INSERT, UPDATE, DELETE ON connectors.ConnectorDefinitions        TO runner_restrictions;
DENY INSERT, UPDATE, DELETE ON connectors.ConnectorDefinitionVersions TO runner_restrictions;
DENY INSERT, UPDATE, DELETE ON connectors.Connections                 TO runner_restrictions;
DENY INSERT, UPDATE, DELETE ON connectors.ConnectionRevisions         TO runner_restrictions;
DENY INSERT, UPDATE, DELETE ON artifacts.TenantArtifactSettings       TO runner_restrictions;
DENY INSERT ON connectors.ConnectionTests                             TO runner_restrictions;
GO
