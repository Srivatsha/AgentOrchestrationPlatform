-- File: 0034_Agents_HardeningColumns.sql
-- build-agent-catalog-hardening (Tier 10), component-technical-specification.md section 21.
-- Closes the catalog's maker-checker gaps in SQL itself:
--   E2  agents.AgentVersions and agents.ToolVersions gain a [RowVersion] (rowversion) column. Publish
--       takes the value the reviewer saw as an expected token; the store compares it inside the publish
--       transaction, after its own UPDLOCK, so a stale token can only add a refusal.
--   C5  agents.ToolVersions gains CapturedToolName and CapturedToolDescription: what the model sees for
--       a pinned tool version, copied from agents.Tools in the publish transaction. Existing Published
--       rows are backfilled from agents.Tools. A Draft carries NULL; a Published row must carry both
--       (CHECK), and the Published-immutable trigger already freezes them after publish.
--   E1  Defence in depth for the new tool maker-checker: a tool version cannot be published by its
--       author when it writes or has a credential scope, and an agent version cannot be published by the
--       author of any pinned tool version that writes or has a credential scope. Both repeat the
--       application rules, so nothing that bypasses the service can skip them.
-- Additive; nothing is dropped or loosened.

ALTER TABLE agents.AgentVersions ADD [RowVersion] ROWVERSION NOT NULL;
GO

ALTER TABLE agents.ToolVersions ADD
    [RowVersion]               ROWVERSION     NOT NULL,
    CapturedToolName           NVARCHAR(100)  NULL,
    CapturedToolDescription    NVARCHAR(1000) NULL;
GO

-- Backfill the identity of already-Published tool versions. The immutability trigger would refuse the
-- UPDATE, so it is switched off for this one statement and switched on again straight after; the
-- migration runs in one transaction, so the window is not visible to anyone else.
DISABLE TRIGGER agents.TR_ToolVersions_PublishedImmutable ON agents.ToolVersions;
GO

UPDATE tv
SET CapturedToolName = t.Name, CapturedToolDescription = t.Description
FROM agents.ToolVersions tv
INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
WHERE tv.Status = 'Published' AND (tv.CapturedToolName IS NULL OR tv.CapturedToolDescription IS NULL);
GO

ENABLE TRIGGER agents.TR_ToolVersions_PublishedImmutable ON agents.ToolVersions;
GO

ALTER TABLE agents.ToolVersions WITH CHECK ADD CONSTRAINT CK_ToolVersions_CapturedIdentity CHECK (
    (Status = 'Draft'     AND CapturedToolName IS NULL     AND CapturedToolDescription IS NULL)
 OR (Status = 'Published' AND CapturedToolName IS NOT NULL AND CapturedToolDescription IS NOT NULL));
GO

-- Publishing a tool version: the captured identity must be exactly the tool's current name and
-- description at that moment (binary comparison), and the author cannot publish a version that writes
-- or has a credential scope.
CREATE TRIGGER agents.TR_ToolVersions_PublishGuard
ON agents.ToolVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.ToolVersionId = i.ToolVersionId
        INNER JOIN agents.Tools t ON t.ToolId = i.ToolId
        WHERE i.Status = 'Published' AND d.Status = 'Draft'
          AND (i.CapturedToolName COLLATE Latin1_General_BIN2 <> t.Name COLLATE Latin1_General_BIN2
            OR DATALENGTH(i.CapturedToolName) <> DATALENGTH(t.Name)
            OR i.CapturedToolDescription COLLATE Latin1_General_BIN2 <> t.Description COLLATE Latin1_General_BIN2
            OR DATALENGTH(i.CapturedToolDescription) <> DATALENGTH(t.Description)))
        THROW 50335, 'agents.ToolVersions: the captured tool identity must equal the tool name and description at publish.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.ToolVersionId = i.ToolVersionId
        WHERE i.Status = 'Published' AND d.Status = 'Draft'
          AND i.PublishedBy = i.AuthoredBy
          AND (i.SideEffect = 'Write' OR i.CredentialScopeName IS NOT NULL))
        THROW 50336, 'agents.ToolVersions: the author cannot publish a version that writes or needs a credential scope.', 1;
END;
GO

-- Publishing an agent version: the publisher must not have authored any pinned tool version that
-- writes or has a credential scope (this adds to, and does not replace, the author rule in
-- TR_AgentVersions_PublishedImmutable).
CREATE TRIGGER agents.TR_AgentVersions_PublisherAuthoredTool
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
          AND EXISTS (
                SELECT 1
                FROM agents.AgentVersionTools avt
                INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
                WHERE avt.AgentVersionId = i.AgentVersionId
                  AND tv.AuthoredBy = i.PublishedBy
                  AND (tv.SideEffect = 'Write' OR tv.CredentialScopeName IS NOT NULL)))
        THROW 50327, 'agents.AgentVersions: the publisher authored a pinned tool version that writes or needs a credential scope.', 1;
END;
GO

-- Two AFTER UPDATE triggers now vet an agent publish. When the publisher is both the author of the version
-- and of a pinned tool, either rule applies; the original author rule is made to run first so the refusal
-- (and its error number, 50324) stays what it was before this migration.
EXEC sp_settriggerorder @triggername = N'agents.TR_AgentVersions_PublishedImmutable', @order = N'First', @stmttype = N'UPDATE';
GO
