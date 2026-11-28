-- File: 0076_Queues_ItemMetadataAttemptsOutput.sql
-- build-queue-dispatch, owner additions of 2026-11-28 (work queue results, reporting fields, failure category, CSV export). No new tables: three JSON columns on queues.QueueItems,
-- the same structure for every queue. Additive and idempotent (safe to run again). 0075 may already be applied to a database, so these changes are a new migration, not an edit of 0075.
--
--   InputMetadata  NVARCHAR(MAX) NULL  NEW. Written ONCE when the item is added: {v, source (workflow|console|email), runId, workflowVersionId, step, batch, row, addedAt, fields{}}.
--                                      An AFTER UPDATE trigger refuses any later change. Cap 8 KB (characters).
--   AttemptsData   NVARCHAR(MAX) NULL  NEW. Written by the queue consumer: {v, attempts:[{n, runId, workflowVersionId, claimedAt, endedAt, outcome, category, reasonCode, errorMessage,
--                                      lastStep, approvals{count, waitSeconds}, truncated?}], summary{attempts, waitSeconds, handlingSeconds, neededPerson}}. Cap 16 KB.
--   OutputData     (existing)          NOW STRUCTURED: {v:1, outcome, result?, resultError?, fields?}, written at run end on success AND failure. Cap 16 KB.
--
-- Each column gets CHECK (NULL, or valid JSON within its cap). Caps count characters (LEN), which is never more than the UTF-8 byte count the application enforces.
--
-- LEGACY OUTPUT: before 0076 a successful item's OutputData was {"runId","attempt","result"?,"resultError"?}. This script REWRITES every such row into the new shape
-- {"v":1,"outcome":"Successful","result"?,"resultError"?} (runId and attempt are dropped from the item: they live in queues.QueueItemRuns). A row that is not valid JSON becomes
-- {"v":1,"outcome":"Successful","resultError":"RESULT_INVALID"}; a row longer than the cap keeps only {"v":1,"outcome":..,"resultError":"RESULT_TOO_LARGE"}. Only then is the CHECK added.
--
-- TRIGGER TR_QueueItems_InputMetadataImmutable (CREATE OR ALTER): set-based and row-keyed (it joins inserted to deleted on ItemId only, so it can neither see nor touch any other
-- row or tenant), refuses an UPDATE that changes InputMetadata once it was non-null (or clears it), rolls the statement back and raises error 51076. Other columns stay updatable.
-- NOTE for code in this repo: SQL Server refuses "UPDATE ... OUTPUT" (without INTO) on a table that has an enabled trigger, so the three claim and sweep statements on
-- queues.QueueItems were changed in the same chunk to OUTPUT ... INTO a table variable and then SELECT it.

IF COL_LENGTH('queues.QueueItems', 'InputMetadata') IS NULL
    ALTER TABLE queues.QueueItems ADD InputMetadata NVARCHAR(MAX) NULL;
GO

IF COL_LENGTH('queues.QueueItems', 'AttemptsData') IS NULL
    ALTER TABLE queues.QueueItems ADD AttemptsData NVARCHAR(MAX) NULL;
GO

-- Normalise legacy OutputData first (idempotent: rows that already carry "v" are left alone).
UPDATE queues.QueueItems
SET OutputData = N'{"v":1,"outcome":"Successful","resultError":"RESULT_INVALID"}'
WHERE OutputData IS NOT NULL AND ISJSON(OutputData) = 0;
GO

UPDATE queues.QueueItems
SET OutputData = JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(OutputData, '$.runId', NULL), '$.attempt', NULL), '$.outcome',
        CASE WHEN StatusId = 3 THEN N'Successful' ELSE N'Failed' END), '$.v', 1)
WHERE OutputData IS NOT NULL AND ISJSON(OutputData) = 1 AND JSON_VALUE(OutputData, '$.v') IS NULL;
GO

-- A legacy row can be a little over the cap (a 16 KiB result plus the wrapper): keep its outcome and say the result did not fit.
UPDATE queues.QueueItems
SET OutputData = N'{"v":1,"outcome":"' + CASE WHEN StatusId = 3 THEN N'Successful' ELSE N'Failed' END + N'","resultError":"RESULT_TOO_LARGE"}'
WHERE OutputData IS NOT NULL AND LEN(OutputData) > 16384;
GO

-- Existing InputMetadata/AttemptsData cannot hold rows on first run (the columns are new), but a re-run after use must not fail: the checks are only added when absent.
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_QueueItems_InputMetadata' AND parent_object_id = OBJECT_ID(N'queues.QueueItems'))
    ALTER TABLE queues.QueueItems ADD CONSTRAINT CK_QueueItems_InputMetadata
        CHECK (InputMetadata IS NULL OR (ISJSON(InputMetadata) = 1 AND LEN(InputMetadata) <= 8192));
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_QueueItems_AttemptsData' AND parent_object_id = OBJECT_ID(N'queues.QueueItems'))
    ALTER TABLE queues.QueueItems ADD CONSTRAINT CK_QueueItems_AttemptsData
        CHECK (AttemptsData IS NULL OR (ISJSON(AttemptsData) = 1 AND LEN(AttemptsData) <= 16384));
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_QueueItems_OutputData' AND parent_object_id = OBJECT_ID(N'queues.QueueItems'))
    ALTER TABLE queues.QueueItems ADD CONSTRAINT CK_QueueItems_OutputData
        CHECK (OutputData IS NULL OR (ISJSON(OutputData) = 1 AND LEN(OutputData) <= 16384));
GO

CREATE OR ALTER TRIGGER queues.TR_QueueItems_InputMetadataImmutable
ON queues.QueueItems
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(InputMetadata)
        RETURN;

    IF EXISTS (SELECT 1
               FROM inserted i
               JOIN deleted d ON d.ItemId = i.ItemId
               WHERE d.InputMetadata IS NOT NULL
                 AND (i.InputMetadata IS NULL OR i.InputMetadata <> d.InputMetadata))
    BEGIN
        IF @@TRANCOUNT > 0
            ROLLBACK TRANSACTION;
        THROW 51076, N'queues.QueueItems.InputMetadata is written once when the item is added and cannot be changed.', 1;
    END
END
GO
