-- File: 0033_Agents_SchemaAndTables.sql
-- build-agent-catalog (Tier 10), component-technical-specification.md section 21.
-- The `agents` schema: reusable Agent and Tool definitions and their versions, plus the integrity
-- rules that make a Published version immutable in SQL itself (a trigger, because a single app_role
-- cannot be granted UPDATE per row; see data-model-specification.md, "agents" schema).
--
-- Differences from the section 21 DDL, all additive and called out in the completion report:
--   * agents.ToolVersions gains PublishedBy (the spec only has it on AgentVersions).
--   * A Draft row has no PublishedAt/PublishedBy and a Published row has both (CHECK constraints).
--   * At most one Draft per agent and per tool (filtered unique index), so concurrent saves
--     converge on one draft instead of forking.
--   * CredentialTargetType and CredentialScopeName are both set or both NULL (CHECK).
--   * ToolVersions.ConnectorType is a FOREIGN KEY to connectors.ConnectorRegistry(ConnectorType),
--     so a tool cannot name a connector that does not exist, whatever code wrote the row.
--   * Limits, instruction text and the JSON fields are bounded by CHECK constraints at SAFE CEILINGS
--     (MaxIterations <= 1000, MaxContextTokens <= 10,000,000, instructions and each JSON field
--     <= 1,000,000 characters). The tighter configured maxima (AgentCatalogLimits) are enforced by the
--     application on save and publish; the ceilings only stop a writer that bypasses the application.
--   * Defence in depth: a row cannot be INSERTED already Published (it must be a Draft that is later
--     published), and the publish-time content-equality checks are case- and trailing-space-sensitive
--     (binary collation plus DATALENGTH), because the default collation ignores both.

CREATE SCHEMA agents;
GO

CREATE TABLE agents.Agents (
    AgentId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Agents PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId), -- NULL = tenant-wide
    Name         NVARCHAR(200)    NOT NULL,
    Description  NVARCHAR(1000)   NULL,
    OwnerUserId  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt    DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ArchivedAt   DATETIME2        NULL,
    INDEX IX_Agents_Tenant_Project (TenantId, ProjectId)
);
GO

CREATE TABLE agents.AgentVersions (
    AgentVersionId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_AgentVersions PRIMARY KEY DEFAULT NEWID(),
    AgentId             UNIQUEIDENTIFIER NOT NULL REFERENCES agents.Agents(AgentId),
    VersionNumber       INT              NOT NULL,
    Status              NVARCHAR(20)     NOT NULL CHECK (Status IN ('Draft', 'Published')),
    SystemInstructions  NVARCHAR(MAX)    NOT NULL CHECK (LEN(SystemInstructions) <= 1000000),
    ModelAlias          NVARCHAR(100)    NULL, -- NULL = the tenant's default route
    MaxIterations       INT              NOT NULL CHECK (MaxIterations > 0 AND MaxIterations <= 1000),
    MaxContextTokens    INT              NOT NULL CHECK (MaxContextTokens > 0 AND MaxContextTokens <= 10000000),
    AuthoredBy          UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId), -- the LAST user to save the content
    PublishedBy         UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    CreatedAt           DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PublishedAt         DATETIME2        NULL,
    CONSTRAINT UQ_AgentVersions_Number UNIQUE (AgentId, VersionNumber),
    CONSTRAINT CK_AgentVersions_PublishFields CHECK (
        (Status = 'Draft'     AND PublishedAt IS NULL     AND PublishedBy IS NULL)
     OR (Status = 'Published' AND PublishedAt IS NOT NULL AND PublishedBy IS NOT NULL))
);
GO

-- One draft per agent: concurrent saves cannot fork the draft.
CREATE UNIQUE INDEX UX_AgentVersions_OneDraft ON agents.AgentVersions (AgentId) WHERE Status = 'Draft';
GO

CREATE TABLE agents.Tools (
    ToolId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Tools PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name         NVARCHAR(100)    NOT NULL, -- the name the model sees
    Description  NVARCHAR(1000)   NOT NULL,
    CreatedAt    DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ArchivedAt   DATETIME2        NULL,
    CONSTRAINT UQ_Tools_Tenant_Name UNIQUE (TenantId, Name)
);
GO

CREATE TABLE agents.ToolVersions (
    ToolVersionId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ToolVersions PRIMARY KEY DEFAULT NEWID(),
    ToolId                UNIQUEIDENTIFIER NOT NULL REFERENCES agents.Tools(ToolId),
    VersionNumber         INT              NOT NULL,
    Status                NVARCHAR(20)     NOT NULL CHECK (Status IN ('Draft', 'Published')),
    ConnectorType         NVARCHAR(100)    NOT NULL REFERENCES connectors.ConnectorRegistry(ConnectorType),
    OperationConfigJson   NVARCHAR(MAX)    NOT NULL CHECK (ISJSON(OperationConfigJson) = 1 AND LEN(OperationConfigJson) <= 1000000),
    InputSchemaJson       NVARCHAR(MAX)    NOT NULL CHECK (ISJSON(InputSchemaJson) = 1 AND LEN(InputSchemaJson) <= 1000000),
    SideEffect            NVARCHAR(20)     NOT NULL CHECK (SideEffect IN ('ReadOnly', 'Write')),
    CredentialTargetType  NVARCHAR(50)     NULL, -- a pointer only, never a secret
    CredentialScopeName   NVARCHAR(100)    NULL,
    AuthoredBy            UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    PublishedBy           UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId), -- added beyond section 21
    CreatedAt             DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PublishedAt           DATETIME2        NULL,
    CONSTRAINT UQ_ToolVersions_Number UNIQUE (ToolId, VersionNumber),
    CONSTRAINT CK_ToolVersions_CredentialPair CHECK (
        (CredentialTargetType IS NULL AND CredentialScopeName IS NULL)
     OR (CredentialTargetType IS NOT NULL AND CredentialScopeName IS NOT NULL)),
    CONSTRAINT CK_ToolVersions_PublishFields CHECK (
        (Status = 'Draft'     AND PublishedAt IS NULL     AND PublishedBy IS NULL)
     OR (Status = 'Published' AND PublishedAt IS NOT NULL AND PublishedBy IS NOT NULL))
);
GO

CREATE UNIQUE INDEX UX_ToolVersions_OneDraft ON agents.ToolVersions (ToolId) WHERE Status = 'Draft';
GO

CREATE TABLE agents.AgentVersionTools (
    AgentVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES agents.AgentVersions(AgentVersionId),
    ToolVersionId   UNIQUEIDENTIFIER NOT NULL REFERENCES agents.ToolVersions(ToolVersionId),
    CONSTRAINT PK_AgentVersionTools PRIMARY KEY (AgentVersionId, ToolVersionId)
);
GO

-- ---------------------------------------------------------------------------------------------
-- Integrity rules. AFTER triggers with THROW: in a trigger the batch is aborted and the surrounding
-- transaction rolled back, so a refused statement leaves nothing behind.
-- ---------------------------------------------------------------------------------------------

-- A Published agent version never changes. A Draft may become Published, but only with its content
-- untouched, every pinned tool version Published, and (maker-checker) not by its author when any
-- pinned tool writes or needs a credential scope.
CREATE TRIGGER agents.TR_AgentVersions_PublishedImmutable
ON agents.AgentVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status = 'Published')
        THROW 50321, 'agents.AgentVersions: a Published version is immutable.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.AgentVersionId = i.AgentVersionId
        WHERE i.Status = 'Published'
          AND (d.AgentId <> i.AgentId
            OR d.VersionNumber <> i.VersionNumber
            OR d.SystemInstructions COLLATE Latin1_General_BIN2 <> i.SystemInstructions COLLATE Latin1_General_BIN2 OR DATALENGTH(d.SystemInstructions) <> DATALENGTH(i.SystemInstructions)
            OR ISNULL(d.ModelAlias, N'') COLLATE Latin1_General_BIN2 <> ISNULL(i.ModelAlias, N'') COLLATE Latin1_General_BIN2 OR DATALENGTH(d.ModelAlias) <> DATALENGTH(i.ModelAlias)
            OR (d.ModelAlias IS NULL AND i.ModelAlias IS NOT NULL)
            OR (d.ModelAlias IS NOT NULL AND i.ModelAlias IS NULL)
            OR d.MaxIterations <> i.MaxIterations
            OR d.MaxContextTokens <> i.MaxContextTokens
            OR d.AuthoredBy <> i.AuthoredBy))
        THROW 50322, 'agents.AgentVersions: content cannot change while publishing.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.AgentVersionTools avt ON avt.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
        WHERE i.Status = 'Published' AND tv.Status <> 'Published')
        THROW 50323, 'agents.AgentVersions: every pinned tool version must be Published first.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        WHERE i.Status = 'Published'
          AND i.PublishedBy = i.AuthoredBy
          AND EXISTS (
                SELECT 1
                FROM agents.AgentVersionTools avt
                INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
                WHERE avt.AgentVersionId = i.AgentVersionId
                  AND (tv.SideEffect = 'Write' OR tv.CredentialScopeName IS NOT NULL)))
        THROW 50324, 'agents.AgentVersions: the author cannot publish a version whose tools write or need a credential scope.', 1;
END;
GO

-- Defence in depth: a version is born a Draft. Publishing is an UPDATE that the guard above vets
-- (content untouched, tools Published, maker-checker); an INSERT that arrives already Published would
-- skip all of that, so it is refused.
CREATE TRIGGER agents.TR_AgentVersions_NotInsertedPublished
ON agents.AgentVersions
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i WHERE i.Status = 'Published')
        THROW 50326, 'agents.AgentVersions: a version cannot be inserted already Published.', 1;
END;
GO

CREATE TRIGGER agents.TR_AgentVersions_PublishedNotDeletable
ON agents.AgentVersions
AFTER DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status = 'Published')
        THROW 50325, 'agents.AgentVersions: a Published version cannot be deleted.', 1;
END;
GO

CREATE TRIGGER agents.TR_ToolVersions_PublishedImmutable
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
            OR d.OperationConfigJson COLLATE Latin1_General_BIN2 <> i.OperationConfigJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.OperationConfigJson) <> DATALENGTH(i.OperationConfigJson)
            OR d.InputSchemaJson COLLATE Latin1_General_BIN2 <> i.InputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.InputSchemaJson) <> DATALENGTH(i.InputSchemaJson)
            OR d.SideEffect COLLATE Latin1_General_BIN2 <> i.SideEffect COLLATE Latin1_General_BIN2 OR DATALENGTH(d.SideEffect) <> DATALENGTH(i.SideEffect)
            OR (d.CredentialTargetType IS NULL AND i.CredentialTargetType IS NOT NULL)
            OR (d.CredentialTargetType IS NOT NULL AND i.CredentialTargetType IS NULL)
            OR d.CredentialTargetType COLLATE Latin1_General_BIN2 <> i.CredentialTargetType COLLATE Latin1_General_BIN2 OR DATALENGTH(d.CredentialTargetType) <> DATALENGTH(i.CredentialTargetType)
            OR (d.CredentialScopeName IS NULL AND i.CredentialScopeName IS NOT NULL)
            OR (d.CredentialScopeName IS NOT NULL AND i.CredentialScopeName IS NULL)
            OR d.CredentialScopeName COLLATE Latin1_General_BIN2 <> i.CredentialScopeName COLLATE Latin1_General_BIN2 OR DATALENGTH(d.CredentialScopeName) <> DATALENGTH(i.CredentialScopeName)
            OR d.AuthoredBy <> i.AuthoredBy))
        THROW 50332, 'agents.ToolVersions: content cannot change while publishing.', 1;
END;
GO

-- Defence in depth: a version is born a Draft. Publishing is an UPDATE that the guard above vets
-- (content untouched, tools Published, maker-checker); an INSERT that arrives already Published would
-- skip all of that, so it is refused.
CREATE TRIGGER agents.TR_ToolVersions_NotInsertedPublished
ON agents.ToolVersions
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i WHERE i.Status = 'Published')
        THROW 50334, 'agents.ToolVersions: a version cannot be inserted already Published.', 1;
END;
GO

CREATE TRIGGER agents.TR_ToolVersions_PublishedNotDeletable
ON agents.ToolVersions
AFTER DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status = 'Published')
        THROW 50333, 'agents.ToolVersions: a Published version cannot be deleted.', 1;
END;
GO

-- The tool links of a Published agent version are frozen, and a link may only join an agent and a
-- tool of the same tenant.
CREATE TRIGGER agents.TR_AgentVersionTools_Guard
ON agents.AgentVersionTools
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1 FROM deleted d
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = d.AgentVersionId
        WHERE av.Status = 'Published')
        THROW 50341, 'agents.AgentVersionTools: the tools of a Published agent version cannot change.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = i.AgentVersionId
        WHERE av.Status = 'Published')
        THROW 50342, 'agents.AgentVersionTools: the tools of a Published agent version cannot change.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
        INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = i.ToolVersionId
        INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
        WHERE a.TenantId <> t.TenantId)
        THROW 50343, 'agents.AgentVersionTools: a tool version from another tenant cannot be pinned.', 1;
END;
GO
