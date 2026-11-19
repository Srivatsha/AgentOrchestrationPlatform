-- File: 0048_Agents_ContractSchemas.sql
-- build-agent-contracts (Tier 10), ADR 0002 (agent contracts and starter agents).
-- An agent version may declare the JSON Schema of its input and of its output (the schema of the
-- `result` member of the output envelope). Both are optional: NULL means a schema-less agent, which
-- keeps behaving as { text } in and out.
--
-- Objects changed
--   agents.AgentVersions.InputSchemaJson   NVARCHAR(MAX) NULL, ISJSON = 1 when present, at most 200000 characters.
--   agents.AgentVersions.OutputSchemaJson  NVARCHAR(MAX) NULL, same rules.
--   agents.TR_AgentVersions_PublishedImmutable  ALTERed: every existing comparison is kept verbatim and both
--                                          new columns join the "content cannot change while publishing" check
--                                          (50322), compared binary and null-aware like ModelAlias. A Published
--                                          row is already refused by ANY update (50321), so a published version's
--                                          schemas are frozen: the publish-time snapshot.
--
-- The database stores the schemas as opaque JSON text. That the text is a valid JSON Schema and holds no
-- secret is checked by the application on save; the CHECK constraints here only stop a writer that bypasses it.
--
-- No data UPDATE exists in this script (ADD of a nullable column is DDL), so the Published-immutable trigger is
-- neither hit nor disabled. Grants: 0033 grants on SCHEMA::agents already cover the columns.
-- Idempotent (COL_LENGTH / OBJECT_ID guards), one DDL step per batch (a CHECK on a new column must be in a
-- later batch than the ADD that creates the column).

IF COL_LENGTH('agents.AgentVersions', 'InputSchemaJson') IS NULL
    ALTER TABLE agents.AgentVersions ADD InputSchemaJson NVARCHAR(MAX) NULL;
GO

IF COL_LENGTH('agents.AgentVersions', 'OutputSchemaJson') IS NULL
    ALTER TABLE agents.AgentVersions ADD OutputSchemaJson NVARCHAR(MAX) NULL;
GO

IF OBJECT_ID('agents.CK_AgentVersions_InputSchemaJson', 'C') IS NULL
    ALTER TABLE agents.AgentVersions WITH CHECK ADD CONSTRAINT CK_AgentVersions_InputSchemaJson
        CHECK (InputSchemaJson IS NULL OR (ISJSON(InputSchemaJson) = 1 AND LEN(InputSchemaJson) <= 200000));
GO

IF OBJECT_ID('agents.CK_AgentVersions_OutputSchemaJson', 'C') IS NULL
    ALTER TABLE agents.AgentVersions WITH CHECK ADD CONSTRAINT CK_AgentVersions_OutputSchemaJson
        CHECK (OutputSchemaJson IS NULL OR (ISJSON(OutputSchemaJson) = 1 AND LEN(OutputSchemaJson) <= 200000));
GO

-- The 0038 definition, every comparison unchanged, plus the two schemas in the publish content check.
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
