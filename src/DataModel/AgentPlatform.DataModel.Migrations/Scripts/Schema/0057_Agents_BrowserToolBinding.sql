-- File: 0054_Agents_BrowserToolBinding.sql
-- build-browser-engine (Tier 10), part 2. Lets a BROWSER tool pin a Browser connection.
--
-- WHY: 0045 created CK_ToolVersions_DefinitionBinding with exactly two shapes: a legacy tool (no pin columns, never the operation 'definition') or an
-- HttpApi definition tool (all three pin columns, the operation key 'definition', ReadOnly, an empty config). A browser tool pins a Browser connection the same
-- way (definition version, connection, operation) but names the browser operation itself as its connector operation key, may be a Write operation, and its
-- connector type is BrowserAutomation. Without a third shape the save path the engine needs cannot store a row.
--
-- WHAT CHANGES: the CHECK is dropped and re-created with the two original shapes UNCHANGED plus a third:
--   ConnectorType = 'BrowserAutomation', all three pin columns set, ConnectorOperationKey equal (binary) to DefinitionOperationKey, an empty
--   OperationConfigJson (so no URL can ride in it) and the operation key is never 'definition'.
-- The HttpApi rules are not weakened: the third branch is reachable only by the exact connector type 'BrowserAutomation' (compared binary), so an HttpApi
-- row still needs the key 'definition', ReadOnly and an empty config, and a legacy row still carries no pin column. The definition-pin trigger
-- (TR_ToolVersions_DefinitionPinGuard, tenancy and definition match, Published pin), the published-immutable trigger and the fixed-parameters check apply to every
-- shape alike. Existing rows satisfy the new check (it only adds a branch), so it is re-created WITH CHECK.
--
-- IDEMPOTENT: the drop is guarded; the add is guarded by the same name.
-- REVERSE: drop the constraint and re-create it with the first two branches of 0045 (rows of the third shape must be removed first).

IF OBJECT_ID(N'agents.CK_ToolVersions_DefinitionBinding', N'C') IS NOT NULL
   AND OBJECT_DEFINITION(OBJECT_ID(N'agents.CK_ToolVersions_DefinitionBinding', N'C')) NOT LIKE N'%BrowserAutomation%'
    ALTER TABLE agents.ToolVersions DROP CONSTRAINT CK_ToolVersions_DefinitionBinding;
GO

IF OBJECT_ID(N'agents.CK_ToolVersions_DefinitionBinding', N'C') IS NULL
    ALTER TABLE agents.ToolVersions WITH CHECK ADD CONSTRAINT CK_ToolVersions_DefinitionBinding CHECK (
        (ConnectorDefinitionVersionId IS NULL AND ConnectionId IS NULL AND DefinitionOperationKey IS NULL
            AND (ConnectorOperationKey IS NULL OR ConnectorOperationKey COLLATE Latin1_General_CI_AS <> N'definition'))
     OR (ConnectorDefinitionVersionId IS NOT NULL AND ConnectionId IS NOT NULL AND DefinitionOperationKey IS NOT NULL
            AND ConnectorOperationKey IS NOT NULL -- an explicit NULL test: NULL = 'definition' is UNKNOWN, which a CHECK would let through
            AND ConnectorOperationKey COLLATE Latin1_General_BIN = N'definition'
            AND SideEffect = N'ReadOnly'
            AND OperationConfigJson = N'{}')
     OR (ConnectorType COLLATE Latin1_General_BIN = N'BrowserAutomation'
            AND ConnectorDefinitionVersionId IS NOT NULL AND ConnectionId IS NOT NULL AND DefinitionOperationKey IS NOT NULL
            AND ConnectorOperationKey IS NOT NULL
            AND ConnectorOperationKey COLLATE Latin1_General_BIN = DefinitionOperationKey COLLATE Latin1_General_BIN
            AND ConnectorOperationKey COLLATE Latin1_General_CI_AS <> N'definition'
            AND OperationConfigJson = N'{}'));
GO
