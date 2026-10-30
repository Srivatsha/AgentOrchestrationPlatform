-- File: 0016_Queues_SchemaAndTables.sql
-- New scope backing component-technical-specification.md §16 / data-model-specification.md §4.1
-- (the orchestrator-console expansion) - build-queues-service (Tier 4). Additive only: no existing
-- script, table, or trigger from any earlier Schema/ script is modified.
--
-- NUMBERING COORDINATION (recorded in .claude/build-status.md's pre-start review for this chunk,
-- re-verified fresh by listing this folder immediately before this file was created): the folder
-- ended at 0015_IdentityAccess_PermissionsAndRolePermissions.sql (build-identity-access-service, a
-- concurrent Tier 4 sibling) at the time this script was written. 0014 was already reserved by
-- build-projects-service because queues.WorkQueues FKs projects.Projects and must sort after it.
-- This script takes the next free number, 0016. A second script, 0016_Queues_SecurityGrants.sql,
-- follows this one alphabetically ("SchemaAndTables" < "SecurityGrants") and grants app_role
-- access to the new schema this script creates - see that file's own header for why it is a
-- separate script rather than an edit of 0011_SecurityGrants_AppRole.sql.
--
-- CREATE SCHEMA must be the first statement in its batch in SQL Server, so this file opens with a
-- GO to end any implicit prior batch, then the schema creation in its own batch.

CREATE SCHEMA queues;
GO

-- Categorical value as data, never a magic string or ad hoc CHECK enum - the same ref.* pattern
-- every other categorical column in this schema already uses (data-model-specification.md §5.1's
-- 1NF/3NF rationale). Seeded with exactly the five values data-model-specification.md §4.1 names,
-- in the order IQueueConsumer's lifecycle moves an item through: New -> InProgress ->
-- Successful | Failed, plus Abandoned for IQueueMaintenanceService's stale-claim sweep.
CREATE TABLE ref.QueueItemStatusCodes (
    StatusId    TINYINT PRIMARY KEY,
    Code        NVARCHAR(20) NOT NULL,
    Description NVARCHAR(200) NOT NULL,
    CONSTRAINT UQ_QueueItemStatusCodes_Code UNIQUE (Code)
);
INSERT INTO ref.QueueItemStatusCodes (StatusId, Code, Description) VALUES
    (1, 'New',        'Awaiting a consumer; eligible for ClaimNextAsync'),
    (2, 'InProgress',  'Claimed by a consumer; StartedAt/ProcessedByConsumerId are set'),
    (3, 'Successful',  'CompleteAsync reported a successful outcome; terminal'),
    (4, 'Failed',      'FailAsync was called and MaxRetries is exhausted; terminal'),
    (5, 'Abandoned',   'Requeued to New by the stale-claim sweep; a transient marker, not a terminal state');

-- Owned by: Work Queues Service (component-technical-specification.md §16). IX_WorkQueues_Tenant
-- backs a future per-tenant queue listing; UQ_WorkQueues_Tenant_Name backs per-tenant name
-- uniqueness. ProjectId is nullable and inline from the start (never an ALTER) - a queue not
-- scoped to any project remains valid and visible under "all projects," mirroring
-- projects.Projects' own optional-ProjectId precedent elsewhere in this file.
CREATE TABLE queues.WorkQueues (
    QueueId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name         NVARCHAR(200) NOT NULL,
    MaxRetries   INT NOT NULL DEFAULT 3,
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_WorkQueues_Tenant_Name UNIQUE (TenantId, Name),
    INDEX IX_WorkQueues_Tenant (TenantId)
);

-- Owned by: Work Queues Service. Carries NEITHER TenantId NOR ProjectId directly - correct per
-- data-model-specification.md §5.1's 3NF argument (both would be functionally dependent on
-- QueueId, duplicating a value already reachable through the parent queues.WorkQueues row), not an
-- omission. IQueueConsumer.ClaimNextAsync (component spec §16) issues one conditional UPDATE
-- against this table keyed on (QueueId, StatusId), ordered by (Priority, CreatedAt) -
-- IX_QueueItems_Claimable below is exactly that query's access path, not a speculative index.
CREATE TABLE queues.QueueItems (
    ItemId                  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    QueueId                 UNIQUEIDENTIFIER NOT NULL REFERENCES queues.WorkQueues(QueueId),
    StatusId                TINYINT NOT NULL REFERENCES ref.QueueItemStatusCodes(StatusId),
    Priority                INT NOT NULL DEFAULT 0,
    SpecificContent         NVARCHAR(MAX) NOT NULL, -- validated JSON
    Reference               NVARCHAR(400) NULL,     -- idempotent-add key; see §16 IQueueWriter
    RetryCount              INT NOT NULL DEFAULT 0,
    ProcessedByConsumerId   UNIQUEIDENTIFIER NULL,
    CreatedAt               DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    StartedAt               DATETIME2 NULL,
    EndedAt                 DATETIME2 NULL,
    DueDate                 DATETIME2 NULL,
    OutputData              NVARCHAR(MAX) NULL,
    ExceptionMessage        NVARCHAR(MAX) NULL,
    INDEX IX_QueueItems_Claimable (QueueId, StatusId, Priority, CreatedAt)
);
GO

-- Corrected 2026-10-02 (recorded in data-model-specification.md §4.1 and this chunk's own
-- build-status.md pre-start review): SQL Server treats multiple NULLs as duplicates in a
-- table-level UNIQUE constraint, so `UNIQUE (QueueId, Reference)` as a constraint would permit at
-- most one reference-less item per queue ever - while IQueueWriter.AddItemAsync's Reference is
-- optional and a null Reference is the ordinary, unlimited case. A filtered unique index (the same
-- idiom this database already uses at hitl.ApprovalTasks.IX_ApprovalTasks_Pending) is the fix: it
-- only applies the constraint to rows where Reference is actually provided.
--
-- SET QUOTED_IDENTIFIER ON is required by SQL Server to create a filtered index and is set
-- explicitly here rather than relied upon as an ambient default: ADO.NET (the real migration
-- runner's connection) defaults it ON, but a developer re-running this script by hand through
-- sqlcmd would otherwise hit "CREATE INDEX failed because the following SET options have incorrect
-- settings: QUOTED_IDENTIFIER" - a documented, non-functional gotcha from this chunk's own
-- pre-start review, not a defect in the DDL itself.
SET QUOTED_IDENTIFIER ON;
GO
CREATE UNIQUE INDEX UQ_QueueItems_Queue_Reference ON queues.QueueItems(QueueId, Reference) WHERE Reference IS NOT NULL;
GO
