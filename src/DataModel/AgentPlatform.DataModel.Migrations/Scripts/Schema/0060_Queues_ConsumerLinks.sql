-- File: 0060_Queues_ConsumerLinks.sql
-- build-queue-consumer (Tier 10, AP milestone): makes queue items actually run. A Queue trigger claims items and starts one run
-- per item; this script holds the data that makes that safe and visible. Numbered 0060 (after the email intake
-- migration 0059, at the merge of master into feat/queue-consumer).
--
-- What it adds (every statement is guarded, so the script is safe to run again)
--   (item 5 below: the email attachment grant for queue-started runs, threat note queue-consumer.md QC26 to QC31.)
--   1. queues.QueueItemRuns          The item-to-run link: one row per (item, attempt). Written BEFORE the run is started with a
--                                    pre-assigned RunId, so a worker crash after the run starts can never lose the link (the
--                                    recovery sweep always finds the run the item is running as). Attempt counts every run ever
--                                    started for the item, so it keeps rising across a manual re-queue (RetryCount resets, the
--                                    attempt does not). ClaimedAt is the item's StartedAt at claim time: it ties the link to ONE
--                                    claim, which is how the sweep tells "this claim already has a run" from an older attempt.
--                                    RunId has NO foreign key to execution.RunHistory on purpose: the row is reserved first and the
--                                    run row is inserted by the run-start service afterwards; a link whose run never appeared is
--                                    how a crash between the two is recognised. LastReconciledAt throttles the engine check for
--                                    runs that stay active (a run paused on an approval for hours is looked at once per interval).
--   2. registry.Triggers.DeletedAt   Soft delete. execution.RunHistory.TriggerId and registry.TriggerFireLog keep a foreign key to
--                                    the trigger, and a deleted trigger must not erase which trigger started past runs.
--   3. tenancy.TenantQuotas.MaxQueueTriggerConcurrency
--                                    The tenant-configured ceiling for one Queue trigger's concurrent runs (default 5). A trigger's
--                                    own maxConcurrency (default 1) can never exceed it; the worker re-applies the ceiling every cycle.
--   4. The consumer identity: service account 'queue-consumer' (fixed id ...0003) holding three service permissions, never a persona.
--        svc.queues.consume           claim, complete, fail and release queue items for a trigger's own queue.
--        svc.runs.start-for-trigger   start the run for a trigger's own workflow (the same permission the trigger scheduler holds).
--        svc.intake.grant-artifacts   write the intake.MessageArtifactGrants row of a run started for a queue item that came from an email (held ONLY by
--                                     queue-consumer; checked in the database before every grant, so revoking it stops grants and the starts that need them).
--      tenancy.ServicePermissions / ServiceAccounts / ServiceAccountPermissions already DENY writes to app_role (0041), so the new
--      rows are as untouchable at runtime as the existing ones. queues.QueueItemRuns is covered by the schema-wide queues grant in 0016.
--   5. intake.MessageArtifactGrants is written by the Platform API host (the queue consumer runs in it), through the app_role schema grant on intake (0059).
--      Nobody edits or deletes a grant: platform_api_restrictions gets DENY UPDATE, DELETE here (mirroring runner_restrictions in 0059; the rows go away only
--      through ON DELETE CASCADE when their message is deleted, which is not a permission check on the grants table).
--      Note on 0059: its comment calls the Runner the writer of grants; since this chunk the writer is the Platform API consumer, so runner_restrictions also gets
--      DENY INSERT here (the Runner never inserts a grant: nothing in the Runner calls the grant store). DENY is idempotent, so a database that already journaled this script
--      gets the same statement applied by hand.

IF OBJECT_ID('queues.QueueItemRuns') IS NULL
BEGIN
    CREATE TABLE queues.QueueItemRuns (
        ItemId           UNIQUEIDENTIFIER NOT NULL
                         CONSTRAINT FK_QueueItemRuns_Item REFERENCES queues.QueueItems(ItemId),
        Attempt          INT              NOT NULL,
        RunId            UNIQUEIDENTIFIER NOT NULL,
        TriggerId        UNIQUEIDENTIFIER NOT NULL
                         CONSTRAINT FK_QueueItemRuns_Trigger REFERENCES registry.Triggers(TriggerId),
        ClaimedAt        DATETIME2        NOT NULL,
        StartedAt        DATETIME2        NOT NULL CONSTRAINT DF_QueueItemRuns_StartedAt DEFAULT SYSUTCDATETIME(),
        LastReconciledAt DATETIME2        NULL,
        CONSTRAINT PK_QueueItemRuns PRIMARY KEY (ItemId, Attempt),
        CONSTRAINT UQ_QueueItemRuns_Run UNIQUE (RunId)
    );
    CREATE INDEX IX_QueueItemRuns_Trigger ON queues.QueueItemRuns (TriggerId, StartedAt);
END
GO

IF COL_LENGTH('registry.Triggers', 'DeletedAt') IS NULL
BEGIN
    ALTER TABLE registry.Triggers ADD DeletedAt DATETIME2 NULL;
END
GO

IF COL_LENGTH('tenancy.TenantQuotas', 'MaxQueueTriggerConcurrency') IS NULL
BEGIN
    ALTER TABLE tenancy.TenantQuotas
        ADD MaxQueueTriggerConcurrency INT NOT NULL
            CONSTRAINT DF_TenantQuotas_MaxQueueTriggerConcurrency DEFAULT 5
            CONSTRAINT CK_TenantQuotas_MaxQueueTriggerConcurrency CHECK (MaxQueueTriggerConcurrency BETWEEN 1 AND 1000);
END
GO

INSERT INTO tenancy.ServicePermissions (PermissionCode, Description)
SELECT v.PermissionCode, v.Description
FROM (VALUES
    (N'svc.queues.consume', N'Claim, complete, fail and release queue items for a Queue trigger''s own queue (queue consumer).'),
    (N'svc.intake.grant-artifacts', N'Write the artifact grant of a run started for a queue item that came from an email (queue consumer only).')
) AS v(PermissionCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServicePermissions p WHERE p.PermissionCode = v.PermissionCode);
GO

INSERT INTO tenancy.ServiceAccounts (ServiceAccountId, ClientId, DisplayName)
SELECT v.Id, v.ClientId, v.DisplayName
FROM (VALUES
    (CONVERT(UNIQUEIDENTIFIER, '3F0A7C10-0000-4000-8000-000000000003'), N'queue-consumer', N'Queue consumer')
) AS v(Id, ClientId, DisplayName)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccounts a WHERE a.ClientId = v.ClientId);
GO

INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode)
SELECT a.ServiceAccountId, v.PermissionCode
FROM (VALUES
    (N'queue-consumer', N'svc.queues.consume'),
    (N'queue-consumer', N'svc.runs.start-for-trigger'),
    (N'queue-consumer', N'svc.intake.grant-artifacts')
) AS v(ClientId, PermissionCode)
JOIN tenancy.ServiceAccounts a ON a.ClientId = v.ClientId
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions x
                  WHERE x.ServiceAccountId = a.ServiceAccountId AND x.PermissionCode = v.PermissionCode);
GO

IF DATABASE_PRINCIPAL_ID('platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE, DELETE ON intake.MessageArtifactGrants TO platform_api_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID('runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT ON intake.MessageArtifactGrants TO runner_restrictions;
END
GO
