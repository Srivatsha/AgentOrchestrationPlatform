-- File: 0083_Ref_CapabilityOperations.sql
-- build-capabilities-17a, owner decision 2026-12-02: "the capability list comes from the database, not from code".
-- 0082 (already applied, not edited) created ref.CapabilityCodes and kept each capability's operations and Read/Write class in code. This script moves that list into data:
--
-- WHAT THIS ADDS
--   ref.CapabilityOperations     (CapabilityKey, OperationKey) primary key; CapabilityKey references ref.CapabilityCodes. DisplayName and Description are shown to people;
--                                IsWrite = 1 marks an operation that changes something (the version then needs a second person to publish); SortOrder orders the list;
--                                IsEnabled = 0 stops NEW declarations of the operation (published versions that already hold it are unchanged: their rows are frozen).
--                                Seeded with today's rows: browser (open_browser, navigate_to_url, click [write], type_into [write], get_text, extract_table),
--                                sql (describe_schema, read_table, query), calculate (evaluate).
--   ref.CapabilityCodes          + SupportsSecureText (browser = 1, others 0): whether the builder may fix a Credential asset NAME for typing a login.
--                                + SortOrder (browser 10, sql 20, calculate 30): the display order of the list (a new column so the order is data too).
--   Code keeps only which capability keys have a run-time adapter (a row without one is listed as not available and cannot be declared) and the rule that browser and sql operation
--   keys exist and are Available in connectors.ConnectorOperations.
--
-- TRIGGERS (both replaced with CREATE OR ALTER; 0082 is not edited)
--   agents.TR_AgentVersions_CapabilityMakerChecker   50348 unchanged number, but the "needs a checker" decision is now DERIVED from ref.CapabilityOperations.IsWrite and from secure text,
--                                                    not read from the stored RequiresChecker flag. An operation that is not in the table counts as a write (fail closed).
--   agents.TR_AgentVersionCapabilities_Guard         the 0082 rules (50344 to 50347 and 50349) unchanged, plus 50350: a new or changed row may not carry secure text when its
--                                                    capability has SupportsSecureText = 0, nor an operation that is not in ref.CapabilityOperations or is disabled.
--                                                    Published rows are frozen first (50344, 50345), so existing published versions never reach the new rule.
--
-- GRANTS: app_role already holds the ref schema grants (0011). Nothing to add.
-- NORMALISATION: one row per (capability, operation); every attribute depends on the whole key.
-- Idempotent: column and table guards, guarded inserts, CREATE OR ALTER for the triggers.
-- REVERSE: restore the 0082 trigger bodies; DROP TABLE ref.CapabilityOperations; ALTER TABLE ref.CapabilityCodes DROP the two defaults and columns SupportsSecureText and SortOrder.

SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'ref.CapabilityCodes', N'SupportsSecureText') IS NULL
    ALTER TABLE ref.CapabilityCodes ADD SupportsSecureText BIT NOT NULL CONSTRAINT DF_CapabilityCodes_SupportsSecureText DEFAULT 0;
GO

IF COL_LENGTH(N'ref.CapabilityCodes', N'SortOrder') IS NULL
    ALTER TABLE ref.CapabilityCodes ADD SortOrder INT NOT NULL CONSTRAINT DF_CapabilityCodes_SortOrder DEFAULT 0;
GO

UPDATE ref.CapabilityCodes SET SupportsSecureText = 1 WHERE CapabilityKey = N'browser' AND SupportsSecureText = 0;
UPDATE ref.CapabilityCodes SET SortOrder = 10 WHERE CapabilityKey = N'browser' AND SortOrder = 0;
UPDATE ref.CapabilityCodes SET SortOrder = 20 WHERE CapabilityKey = N'sql' AND SortOrder = 0;
UPDATE ref.CapabilityCodes SET SortOrder = 30 WHERE CapabilityKey = N'calculate' AND SortOrder = 0;
GO

IF OBJECT_ID(N'ref.CapabilityOperations') IS NULL
BEGIN
    CREATE TABLE ref.CapabilityOperations (
        CapabilityKey  NVARCHAR(50)  NOT NULL CONSTRAINT FK_CapabilityOperations_Capability REFERENCES ref.CapabilityCodes (CapabilityKey),
        OperationKey   NVARCHAR(100) NOT NULL, -- the connector operation key (for calculate, the platform's own key)
        DisplayName    NVARCHAR(100) NOT NULL,
        Description    NVARCHAR(300) NOT NULL,
        IsWrite        BIT           NOT NULL,
        SortOrder      INT           NOT NULL CONSTRAINT DF_CapabilityOperations_SortOrder DEFAULT 0,
        IsEnabled      BIT           NOT NULL CONSTRAINT DF_CapabilityOperations_IsEnabled DEFAULT 1,
        CONSTRAINT PK_CapabilityOperations PRIMARY KEY (CapabilityKey, OperationKey)
    );
END
GO

-- Seed rows: one guarded insert per row, so a re-run adds nothing and never overwrites a value an owner has since changed.
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'open_browser')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'open_browser', N'Open browser', N'Open the browser on the connection''s start page.', 0, 10, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'navigate_to_url')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'navigate_to_url', N'Go to a page', N'Go to another page the connection allows.', 0, 20, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'click')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'click', N'Click', N'Click an element on the page.', 1, 30, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'type_into')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'type_into', N'Type text', N'Type text into a field.', 1, 40, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'get_text')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'get_text', N'Read text', N'Read the text of an element.', 0, 50, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'extract_table')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'extract_table', N'Read a table', N'Read a table from the page.', 0, 60, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'sql' AND OperationKey = N'describe_schema')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'sql', N'describe_schema', N'Describe schema', N'List the tables and columns the connection exposes.', 0, 10, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'sql' AND OperationKey = N'read_table')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'sql', N'read_table', N'Read a table', N'Read rows from an exposed table.', 0, 20, 1);
IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'sql' AND OperationKey = N'query')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'sql', N'query', N'Approved query', N'Run an approved query by its name and description.', 0, 30, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'calculate' AND OperationKey = N'evaluate')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'calculate', N'evaluate', N'Evaluate', N'Evaluate an expression.', 0, 10, 1);
GO

-- The capability declarations of a Published agent version are frozen; a row joins an agent and a connection of the same tenant; the connection (or its absence) and its engine match the
-- capability; (0083) secure text only where the capability supports it, and only operations that exist and are enabled.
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

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN ref.CapabilityCodes cc ON cc.CapabilityKey = i.CapabilityKey
        WHERE i.SecureTextAssetName IS NOT NULL AND cc.SupportsSecureText = 0)
        OR EXISTS (
        SELECT 1 FROM inserted i
        CROSS APPLY OPENJSON(i.AllowedOperations) j
        WHERE NOT EXISTS (
            SELECT 1 FROM ref.CapabilityOperations co
            WHERE co.CapabilityKey = i.CapabilityKey AND co.OperationKey = j.[value] COLLATE Latin1_General_BIN2 AND co.IsEnabled = 1))
        THROW 50350, 'agents.AgentVersionCapabilities: secure text needs a capability that supports it, and every allowed operation must exist and be enabled.', 1;
END;
GO

-- Maker-checker repeated in SQL: the author (last saver) cannot publish a version that declares a write operation or secure text. The decision is derived here from
-- ref.CapabilityOperations.IsWrite and the secure-text column; the stored RequiresChecker flag is not trusted. An operation missing from the table counts as a write (fail closed).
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
          AND EXISTS (
              SELECT 1 FROM agents.AgentVersionCapabilities c
              WHERE c.AgentVersionId = i.AgentVersionId
                AND (c.SecureTextAssetName IS NOT NULL
                     OR EXISTS (
                         SELECT 1 FROM OPENJSON(c.AllowedOperations) j
                         WHERE NOT EXISTS (
                             SELECT 1 FROM ref.CapabilityOperations co
                             WHERE co.CapabilityKey = c.CapabilityKey AND co.OperationKey = j.[value] COLLATE Latin1_General_BIN2 AND co.IsWrite = 0)))))
        THROW 50348, 'agents.AgentVersions: the author cannot publish a version whose capabilities write or use secure text.', 1;
END;
GO
