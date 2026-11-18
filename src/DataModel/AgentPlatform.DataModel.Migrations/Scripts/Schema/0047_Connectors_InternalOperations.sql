-- File: 0047_Connectors_InternalOperations.sql
-- Marks the engine entries of a connector that are not a tool author's pick. The HttpApi 'definition' operation
-- (the engine entry for definition-backed tools, 0045) was listed in the tool editor as an operation to choose;
-- choosing it directly can never work, because a definition tool needs the three pin columns. The catalog now
-- flags it, so the operations routes omit it and a direct pick is refused with OPERATION_NOT_AVAILABLE.
--
-- WHAT CHANGES: connectors.ConnectorOperations gets IsInternal BIT NOT NULL DEFAULT 0, and the existing
-- HttpApi 'definition' row is set to IsInternal = 1. The runtime registrar writes the flag from the embedded
-- manifest ("internal": true) on every start, so this script and the manifest agree.
--
-- IDEMPOTENT: the column is added only when missing and the update only touches a row not yet flagged.
-- A fresh database (HttpApi row not yet present) is unaffected; the registrar inserts the row with the flag.
--
-- REVERSE: ALTER TABLE connectors.ConnectorOperations DROP CONSTRAINT DF_ConnectorOperations_IsInternal;
--          ALTER TABLE connectors.ConnectorOperations DROP COLUMN IsInternal;

IF COL_LENGTH('connectors.ConnectorOperations', 'IsInternal') IS NULL
BEGIN
    ALTER TABLE connectors.ConnectorOperations
        ADD IsInternal BIT NOT NULL CONSTRAINT DF_ConnectorOperations_IsInternal DEFAULT 0;
END
GO

UPDATE connectors.ConnectorOperations
SET IsInternal = 1
WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition' AND IsInternal = 0;
GO
