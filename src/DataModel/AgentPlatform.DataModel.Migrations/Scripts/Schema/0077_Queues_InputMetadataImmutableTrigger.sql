-- File: 0077_Queues_InputMetadataImmutableTrigger.sql
-- build-queue-dispatch, owner decision of 2026-11-29: restore the database-level write-once rule on queues.QueueItems.InputMetadata. Migration 0076 dropped the trigger because some UPDATE
-- statements on the table used OUTPUT without INTO, which SQL Server refuses on a table with an enabled trigger (error 334). Every UPDATE ... OUTPUT on queues.QueueItems in this repo
-- (the two claim statements in EfQueueConsumer and the stale-claim recovery in EfQueueMaintenanceService) now uses OUTPUT ... INTO a table variable, and a test scans the source for
-- any that does not, so the trigger can return. EF's own updates of the table use no OUTPUT (no generated columns), and the entity mapping declares the trigger (HasTrigger) so EF would
-- use OUTPUT ... INTO even if one is ever added.
--
-- TRIGGER TR_QueueItems_InputMetadataImmutable (AFTER UPDATE): set-based and row-keyed (it joins inserted to deleted on ItemId only, so it can neither see nor touch any other row or
-- tenant). It refuses an UPDATE that changes InputMetadata once it was non-null (or clears it), rolls the statement back and raises error 51076. Setting it from NULL, rewriting the same
-- text and updating any other column are allowed. Idempotent: CREATE OR ALTER, safe to run again.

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
