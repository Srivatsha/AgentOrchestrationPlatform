-- File: 0082_Agents_VersionCapabilities.sql
-- build-capabilities-17a (queue step 17a; design .claude/skills/build-capability-catalog-and-assistant/step17-brief.md sections 2 and 4).
-- An agent version DECLARES the capabilities it may use ("may use Browser on Vendor Portal"). This script adds the data only; nothing reads the rows at run time yet (17b).
-- Additive: two new tables and two new triggers. No existing table, constraint or trigger is changed.
--
-- WHAT THIS ADDS
--   ref.CapabilityCodes                 the capability keys the platform knows (browser, sql, calculate) with whether each needs a connection and which engine type that connection must have.
--                                       The operations of each capability, and their Read/Write class, live in code (CapabilityRegistry) next to a test that checks them against connectors.ConnectorOperations.
--   agents.AgentVersionCapabilities     (AgentVersionId, CapabilityKey) primary key = unique per version and capability = ONE connection per capability per version (owner decision 1).
--       ConnectionId          the fixed connection; NULL only for a capability that needs none (calculate). Trigger-enforced against ref.CapabilityCodes.RequiresConnection.
--       AllowedOperations     JSON array of connector operation keys (for example ["open_browser","click"]); never empty.
--       SecureTextAssetName   optional NAME of a Credential asset the builder fixes for typing a login (owner decision 4); never a value.
--       RequiresChecker       set by the application when an allowed operation writes (click, type_into) or secure text is set: the version then needs a second person to publish (owner decision 3).
--       TenantId              the agent's tenant; the trigger refuses a row whose tenant differs from the agent's or the connection's.
--
-- TRIGGERS (THROW numbers 50344-50348, the free numbers after the agents series 50321-50343)
--   TR_AgentVersionCapabilities_Guard         50344 delete from a Published version, 50345 insert or update of a row of a Published version,
--                                             50346 tenant mismatch (agent or connection), 50347 connection presence disagrees with ref.CapabilityCodes.RequiresConnection,
--                                             50349 the connection's engine type disagrees with ref.CapabilityCodes.EngineType.
--   TR_AgentVersions_CapabilityMakerChecker   50348 the author cannot publish a version that declares a capability with RequiresChecker = 1 (a separate trigger, so the earlier
--                                             publish trigger TR_AgentVersions_PublishedImmutable is left exactly as 0064 defined it).
--
-- GRANTS: app_role already holds the schema-wide grants on agents (0011/0033 pattern) and ref (0011). Nothing to add.
-- NORMALISATION: one row per (version, capability); every attribute depends on the whole key. TenantId repeats the agent's tenant, checked by the trigger.
-- Idempotent: table guards, CREATE OR ALTER for triggers, MERGE-free guarded inserts for the reference rows.
-- REVERSE: DROP TRIGGER agents.TR_AgentVersions_CapabilityMakerChecker; DROP TABLE agents.AgentVersionCapabilities (its guard trigger goes with it); DROP TABLE ref.CapabilityCodes.

SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'ref.CapabilityCodes') IS NULL
BEGIN
    CREATE TABLE ref.CapabilityCodes (
        CapabilityKey       NVARCHAR(50)  NOT NULL CONSTRAINT PK_CapabilityCodes PRIMARY KEY,
        DisplayName         NVARCHAR(100) NOT NULL,
        RequiresConnection  BIT           NOT NULL,
        EngineType          NVARCHAR(50)  NULL, -- the connectors.ConnectorDefinitions.EngineType a connection must have; NULL when no connection is used
        Description         NVARCHAR(300) NOT NULL,
        CONSTRAINT CK_CapabilityCodes_EngineWhenConnected CHECK ((RequiresConnection = 1 AND EngineType IS NOT NULL) OR (RequiresConnection = 0 AND EngineType IS NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityCodes WHERE CapabilityKey = N'browser')
    INSERT INTO ref.CapabilityCodes (CapabilityKey, DisplayName, RequiresConnection, EngineType, Description)
    VALUES (N'browser', N'Browser', 1, N'Browser', N'Open pages, read text and tables, and (when allowed) click and type on one approved web connection.');
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityCodes WHERE CapabilityKey = N'sql')
    INSERT INTO ref.CapabilityCodes (CapabilityKey, DisplayName, RequiresConnection, EngineType, Description)
    VALUES (N'sql', N'SQL data', 1, N'Relational', N'Describe the schema, read tables and run approved queries on one approved database connection. Read-only.');
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityCodes WHERE CapabilityKey = N'calculate')
    INSERT INTO ref.CapabilityCodes (CapabilityKey, DisplayName, RequiresConnection, EngineType, Description)
    VALUES (N'calculate', N'Calculate', 0, NULL, N'Evaluate an expression with the platform expression engine. Uses no connection.');
GO

IF OBJECT_ID(N'agents.AgentVersionCapabilities') IS NULL
BEGIN
    CREATE TABLE agents.AgentVersionCapabilities (
        AgentVersionId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_AgentVersionCapabilities_Version REFERENCES agents.AgentVersions (AgentVersionId),
        CapabilityKey        NVARCHAR(50)     NOT NULL CONSTRAINT FK_AgentVersionCapabilities_Capability REFERENCES ref.CapabilityCodes (CapabilityKey),
        TenantId             UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_AgentVersionCapabilities_Tenant REFERENCES tenancy.Tenants (TenantId),
        ConnectionId         UNIQUEIDENTIFIER NULL     CONSTRAINT FK_AgentVersionCapabilities_Connection REFERENCES connectors.Connections (ConnectionId),
        AllowedOperations    NVARCHAR(1000)   NOT NULL,
        SecureTextAssetName  NVARCHAR(200)    NULL,
        RequiresChecker      BIT              NOT NULL CONSTRAINT DF_AgentVersionCapabilities_RequiresChecker DEFAULT 0,
        CreatedAt            DATETIME2        NOT NULL CONSTRAINT DF_AgentVersionCapabilities_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_AgentVersionCapabilities PRIMARY KEY (AgentVersionId, CapabilityKey),
        CONSTRAINT CK_AgentVersionCapabilities_Operations CHECK (ISJSON(AllowedOperations) = 1 AND LEFT(LTRIM(AllowedOperations), 1) = N'[' AND AllowedOperations <> N'[]'),
        CONSTRAINT CK_AgentVersionCapabilities_SecureText CHECK (SecureTextAssetName IS NULL OR (LEN(SecureTextAssetName) > 0 AND RequiresChecker = 1))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AgentVersionCapabilities_Tenant_Connection' AND object_id = OBJECT_ID(N'agents.AgentVersionCapabilities'))
    CREATE INDEX IX_AgentVersionCapabilities_Tenant_Connection ON agents.AgentVersionCapabilities (TenantId, ConnectionId);
GO

-- The capability declarations of a Published agent version are frozen; a row joins an agent and a connection of the same tenant; the connection (or its absence) and its engine match the capability.
CREATE OR ALTER TRIGGER agents.TR_AgentVersionCapabilities_Guard
ON agents.AgentVersionCapabilities
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1 FROM deleted d
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = d.AgentVersionId
        WHERE av.Status = 'Published')
        THROW 50344, 'agents.AgentVersionCapabilities: the capabilities of a Published agent version cannot change.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = i.AgentVersionId
        WHERE av.Status = 'Published')
        THROW 50345, 'agents.AgentVersionCapabilities: the capabilities of a Published agent version cannot change.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
        WHERE a.TenantId <> i.TenantId)
        OR EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN connectors.Connections c ON c.ConnectionId = i.ConnectionId
        WHERE c.TenantId <> i.TenantId)
        THROW 50346, 'agents.AgentVersionCapabilities: the agent and the connection must belong to the row''s tenant.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN ref.CapabilityCodes cc ON cc.CapabilityKey = i.CapabilityKey
        WHERE (cc.RequiresConnection = 1 AND i.ConnectionId IS NULL)
           OR (cc.RequiresConnection = 0 AND i.ConnectionId IS NOT NULL))
        THROW 50347, 'agents.AgentVersionCapabilities: a connection is required exactly when the capability uses one.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN ref.CapabilityCodes cc ON cc.CapabilityKey = i.CapabilityKey
        INNER JOIN connectors.Connections c ON c.ConnectionId = i.ConnectionId
        INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId
        WHERE cc.EngineType IS NOT NULL AND d.EngineType <> cc.EngineType)
        THROW 50349, 'agents.AgentVersionCapabilities: the connection has the wrong engine type for the capability.', 1;
END;
GO

-- Maker-checker repeated in SQL: the author (last saver) cannot publish a version that declares a write operation or secure text.
CREATE OR ALTER TRIGGER agents.TR_AgentVersions_CapabilityMakerChecker
ON agents.AgentVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.AgentVersionId = i.AgentVersionId
        WHERE i.Status = 'Published' AND d.Status = 'Draft'
          AND i.PublishedBy = i.AuthoredBy
          AND EXISTS (SELECT 1 FROM agents.AgentVersionCapabilities c WHERE c.AgentVersionId = i.AgentVersionId AND c.RequiresChecker = 1))
        THROW 50348, 'agents.AgentVersions: the author cannot publish a version whose capabilities write or use secure text.', 1;
END;
GO
