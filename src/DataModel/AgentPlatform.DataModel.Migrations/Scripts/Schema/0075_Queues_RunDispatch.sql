-- File: 0075_Queues_RunDispatch.sql
-- build-queue-dispatch (queue step 13, threat note docs/architecture/threat-models/queue-dispatch.md, controls QD-C01..QD-C21).
-- Additive and idempotent: safe to run again.
--
--   1. queues.QueueItems gets four nullable columns (existing rows keep NULL, so nothing about an existing item changes):
--        BatchId         NVARCHAR(100)  the author's grouping text of one dispatch (read back by the "Read queue items" step).
--        AddedByRunId    UNIQUEIDENTIFIER the run whose "Add to queue" step created the item (NULL for every other source: Console, email intake).
--        AddedByNodeKey  NVARCHAR(300)  "<nodeId>#<visit>" of that step, built by the Runner from orchestration state (idempotency key, with the run and queue).
--        DispatchDepth   TINYINT        how many dispatch hops produced the item (NULL = not added by a run); bounds A->B->C chains (QD-C11).
--   2. A filtered UNIQUE index (QueueId, AddedByRunId, AddedByNodeKey) WHERE AddedByRunId IS NOT NULL: the insert-first idempotency of QD-C07.
--      Two filtered indexes for the per-run count (500 per run, QD-C10) and the batch read.
--   3. The two service permissions of the new Platform API routes, granted to agent-runner ONLY (QD-C01). No persona gets them; no user holds a svc.* code.
--   4. DENY INSERT, UPDATE, DELETE ON SCHEMA::queues TO runner_restrictions (QD-C02, same deny-only role as 0045/0053/0060): the Runner writes queue items only through
--      the Platform API, never into SQL. Deployment adds the Runner's database login to the role.

IF COL_LENGTH('queues.QueueItems', 'BatchId') IS NULL
    ALTER TABLE queues.QueueItems ADD BatchId NVARCHAR(100) NULL;
GO

IF COL_LENGTH('queues.QueueItems', 'AddedByRunId') IS NULL
    ALTER TABLE queues.QueueItems ADD AddedByRunId UNIQUEIDENTIFIER NULL;
GO

IF COL_LENGTH('queues.QueueItems', 'AddedByNodeKey') IS NULL
    ALTER TABLE queues.QueueItems ADD AddedByNodeKey NVARCHAR(300) NULL;
GO

IF COL_LENGTH('queues.QueueItems', 'DispatchDepth') IS NULL
    ALTER TABLE queues.QueueItems ADD DispatchDepth TINYINT NULL;
GO

-- Filtered indexes need QUOTED_IDENTIFIER ON (set explicitly, as 0016 does).
SET QUOTED_IDENTIFIER ON;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UQ_QueueItems_AddedByRun' AND object_id = OBJECT_ID(N'queues.QueueItems'))
    CREATE UNIQUE INDEX UQ_QueueItems_AddedByRun ON queues.QueueItems (QueueId, AddedByRunId, AddedByNodeKey) WHERE AddedByRunId IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_QueueItems_AddedByRun' AND object_id = OBJECT_ID(N'queues.QueueItems'))
    CREATE INDEX IX_QueueItems_AddedByRun ON queues.QueueItems (AddedByRunId) WHERE AddedByRunId IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_QueueItems_Batch' AND object_id = OBJECT_ID(N'queues.QueueItems'))
    CREATE INDEX IX_QueueItems_Batch ON queues.QueueItems (QueueId, BatchId, CreatedAt) WHERE BatchId IS NOT NULL;
GO

INSERT INTO tenancy.ServicePermissions (PermissionCode, Description)
SELECT v.PermissionCode, v.Description
FROM (VALUES
    (N'svc.queues.add-from-run',  N'Add one item to a queue of the run''s own project, from an "Add to queue" step of an active run (Runner).'),
    (N'svc.queues.read-from-run', N'Read items of a queue of the run''s own project, from a "Read queue items" step of an active run (Runner).')
) AS v(PermissionCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServicePermissions p WHERE p.PermissionCode = v.PermissionCode);
GO

INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode)
SELECT a.ServiceAccountId, v.PermissionCode
FROM (VALUES
    (N'agent-runner', N'svc.queues.add-from-run'),
    (N'agent-runner', N'svc.queues.read-from-run')
) AS v(ClientId, PermissionCode)
JOIN tenancy.ServiceAccounts a ON a.ClientId = v.ClientId
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions x
                  WHERE x.ServiceAccountId = a.ServiceAccountId AND x.PermissionCode = v.PermissionCode);
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON SCHEMA::queues TO runner_restrictions;
END
GO
