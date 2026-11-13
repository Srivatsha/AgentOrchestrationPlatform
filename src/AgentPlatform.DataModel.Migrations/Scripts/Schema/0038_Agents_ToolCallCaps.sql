-- File: 0038_Agents_ToolCallCaps.sql
-- build-agent-tool-calling (Tier 10), component-technical-specification.md section 21.
-- Tool-call limits become data on each agent version, bounded by a tenant-wide maximum, replacing the
-- fixed 8 per response and 32 per node that lived in code.
--
-- Objects changed or created
--   agents.AgentVersions.MaxToolCallsPerResponse  INT NOT NULL, named default 8, CHECK 1..64. How many tool
--                                                 calls the model may make in ONE response.
--   agents.AgentVersions.MaxToolCallsPerNode      INT NOT NULL, named default 32, CHECK 1..1000. How many
--                                                 tool calls one agent.invoke node may make in total.
--   CK_AgentVersions_ToolCallCapsOrder            per response <= per node.
--   agents.TR_AgentVersions_PublishedImmutable    ALTERed: every existing comparison is kept verbatim and
--                                                 both new columns join the "content cannot change while
--                                                 publishing" check (50322). A Published row is already
--                                                 refused by ANY update (50321), so a published version's
--                                                 caps are frozen: that is the publish-time snapshot.
--   agents.TenantAgentSettings                    One optional row per tenant holding the tenant maximums
--                                                 and who last changed them. NO ROW means the platform
--                                                 defaults (8 and 32), applied in code. The executor
--                                                 enforces min(version cap, current tenant maximum); lowering
--                                                 a maximum never edits a version.
--
-- Backfill and the immutability trigger: ALTER TABLE ... ADD <col> NOT NULL DEFAULT fills existing rows
-- (Draft and Published) from the default. That is DDL, not an UPDATE, so no DML trigger fires and the
-- Published-immutable trigger is neither hit nor disabled; no data UPDATE statement exists in this script.
--
-- Grants: none needed. 0033_Agents_SecurityGrants.sql grants SELECT/INSERT/UPDATE/DELETE on SCHEMA::agents
-- to app_role, which covers the new table (the Runner and the Gateway both connect as app_role).
--
-- Idempotent (COL_LENGTH / OBJECT_ID guards), one DDL step per batch (a CHECK on a new column must be in a
-- later batch than the ADD that creates the column).

IF COL_LENGTH('agents.AgentVersions', 'MaxToolCallsPerResponse') IS NULL
    ALTER TABLE agents.AgentVersions ADD MaxToolCallsPerResponse INT NOT NULL
        CONSTRAINT DF_AgentVersions_MaxToolCallsPerResponse DEFAULT 8;
GO

IF COL_LENGTH('agents.AgentVersions', 'MaxToolCallsPerNode') IS NULL
    ALTER TABLE agents.AgentVersions ADD MaxToolCallsPerNode INT NOT NULL
        CONSTRAINT DF_AgentVersions_MaxToolCallsPerNode DEFAULT 32;
GO

IF OBJECT_ID('agents.CK_AgentVersions_MaxToolCallsPerResponse', 'C') IS NULL
    ALTER TABLE agents.AgentVersions WITH CHECK ADD CONSTRAINT CK_AgentVersions_MaxToolCallsPerResponse
        CHECK (MaxToolCallsPerResponse BETWEEN 1 AND 64);
GO

IF OBJECT_ID('agents.CK_AgentVersions_MaxToolCallsPerNode', 'C') IS NULL
    ALTER TABLE agents.AgentVersions WITH CHECK ADD CONSTRAINT CK_AgentVersions_MaxToolCallsPerNode
        CHECK (MaxToolCallsPerNode BETWEEN 1 AND 1000);
GO

IF OBJECT_ID('agents.CK_AgentVersions_ToolCallCapsOrder', 'C') IS NULL
    ALTER TABLE agents.AgentVersions WITH CHECK ADD CONSTRAINT CK_AgentVersions_ToolCallCapsOrder
        CHECK (MaxToolCallsPerResponse <= MaxToolCallsPerNode);
GO

-- The 0033 definition, every comparison unchanged, plus the two caps in the publish content check.
ALTER TRIGGER agents.TR_AgentVersions_PublishedImmutable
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
            OR d.MaxToolCallsPerResponse <> i.MaxToolCallsPerResponse
            OR d.MaxToolCallsPerNode <> i.MaxToolCallsPerNode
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

-- ALTER TRIGGER drops a First/Last order attribute, so 0034's ordering is set again (idempotent).
EXEC sp_settriggerorder @triggername = N'agents.TR_AgentVersions_PublishedImmutable', @order = N'First', @stmttype = N'UPDATE';
GO

IF OBJECT_ID('agents.TenantAgentSettings', 'U') IS NULL
    CREATE TABLE agents.TenantAgentSettings (
        TenantId                UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TenantAgentSettings PRIMARY KEY
                                    CONSTRAINT FK_TenantAgentSettings_Tenant REFERENCES tenancy.Tenants(TenantId),
        MaxToolCallsPerResponse INT              NOT NULL CONSTRAINT CK_TenantAgentSettings_PerResponse CHECK (MaxToolCallsPerResponse BETWEEN 1 AND 64),
        MaxToolCallsPerNode     INT              NOT NULL CONSTRAINT CK_TenantAgentSettings_PerNode CHECK (MaxToolCallsPerNode BETWEEN 1 AND 1000),
        UpdatedAt               DATETIME2        NOT NULL CONSTRAINT DF_TenantAgentSettings_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId         UNIQUEIDENTIFIER NULL CONSTRAINT FK_TenantAgentSettings_User REFERENCES tenancy.Users(UserId),
        CONSTRAINT CK_TenantAgentSettings_Order CHECK (MaxToolCallsPerResponse <= MaxToolCallsPerNode)
    );
GO
