-- File: 0064_Agents_ToolResultWindowAndCacheTokens.sql
-- build-agent-execution-performance (Tier 10). Prompt-cache token counts on the cost ledger and the tool-result
-- window settings for agent runs.
--
-- Objects changed or created
--   observability.CostLedger.CacheReadTokens   INT NOT NULL DEFAULT 0. Prompt tokens served from the provider's
--                                              prompt cache (a subset of PromptTokens, which stays the TOTAL input).
--   observability.CostLedger.CacheWriteTokens  INT NOT NULL DEFAULT 0. Prompt tokens written to the provider cache.
--   agents.TenantAgentSettings.ToolResultWindow INT NULL, CHECK 0..50. Tenant default for how many of the newest tool
--                                              results an agent run keeps in full; NULL means the platform default (3).
--   agents.AgentVersions.ToolResultWindow      INT NULL, CHECK 0..50. Per version; NULL means the tenant default.
--                                              0 turns windowing off.
--   agents.TR_AgentVersions_PublishedImmutable ALTERed: the 0048 definition verbatim plus a null-safe comparison of
--                                              ToolResultWindow, so a published version's window is frozen like its other
--                                              settings.
--
-- Backfill: ADD COLUMN with a default (NOT NULL) or as NULL is DDL, not an UPDATE, so the immutability trigger does not
-- fire and no data UPDATE exists in this script. Existing rows read as 0 cached tokens and a NULL window.
-- Grants: none needed (app_role already has rights on both schemas).
-- Idempotent (COL_LENGTH / OBJECT_ID guards); one DDL step per batch.

IF COL_LENGTH('observability.CostLedger', 'CacheReadTokens') IS NULL
    ALTER TABLE observability.CostLedger ADD CacheReadTokens INT NOT NULL
        CONSTRAINT DF_CostLedger_CacheReadTokens DEFAULT 0;
GO

IF COL_LENGTH('observability.CostLedger', 'CacheWriteTokens') IS NULL
    ALTER TABLE observability.CostLedger ADD CacheWriteTokens INT NOT NULL
        CONSTRAINT DF_CostLedger_CacheWriteTokens DEFAULT 0;
GO

IF COL_LENGTH('agents.TenantAgentSettings', 'ToolResultWindow') IS NULL
    ALTER TABLE agents.TenantAgentSettings ADD ToolResultWindow INT NULL;
GO

IF OBJECT_ID('agents.CK_TenantAgentSettings_ToolResultWindow', 'C') IS NULL
    ALTER TABLE agents.TenantAgentSettings WITH CHECK ADD CONSTRAINT CK_TenantAgentSettings_ToolResultWindow
        CHECK (ToolResultWindow IS NULL OR ToolResultWindow BETWEEN 0 AND 50);
GO

IF COL_LENGTH('agents.AgentVersions', 'ToolResultWindow') IS NULL
    ALTER TABLE agents.AgentVersions ADD ToolResultWindow INT NULL;
GO

IF OBJECT_ID('agents.CK_AgentVersions_ToolResultWindow', 'C') IS NULL
    ALTER TABLE agents.AgentVersions WITH CHECK ADD CONSTRAINT CK_AgentVersions_ToolResultWindow
        CHECK (ToolResultWindow IS NULL OR ToolResultWindow BETWEEN 0 AND 50);
GO

-- The 0048 definition, every comparison unchanged, plus ToolResultWindow in the publish content check.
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
            OR (d.InputSchemaJson IS NULL AND i.InputSchemaJson IS NOT NULL)
            OR (d.InputSchemaJson IS NOT NULL AND i.InputSchemaJson IS NULL)
            OR d.InputSchemaJson COLLATE Latin1_General_BIN2 <> i.InputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.InputSchemaJson) <> DATALENGTH(i.InputSchemaJson)
            OR (d.OutputSchemaJson IS NULL AND i.OutputSchemaJson IS NOT NULL)
            OR (d.OutputSchemaJson IS NOT NULL AND i.OutputSchemaJson IS NULL)
            OR d.OutputSchemaJson COLLATE Latin1_General_BIN2 <> i.OutputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.OutputSchemaJson) <> DATALENGTH(i.OutputSchemaJson)
            OR (d.ToolResultWindow IS NULL AND i.ToolResultWindow IS NOT NULL)
            OR (d.ToolResultWindow IS NOT NULL AND i.ToolResultWindow IS NULL)
            OR d.ToolResultWindow <> i.ToolResultWindow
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
