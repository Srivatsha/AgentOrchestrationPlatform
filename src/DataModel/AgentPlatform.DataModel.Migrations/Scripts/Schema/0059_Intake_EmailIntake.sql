-- File: 0059_Intake_EmailIntake.sql
-- build-email-intake (threat model docs/architecture/threat-models/email-intake.md). Provisionally 0056; renumbered 0059 when master (connection wizard 0053-0055,
-- browser engine 0056-0058) was merged into the branch on 2026-11-20. Idempotent: every statement is guarded; one DDL step per batch. A database that ran this
-- script under its provisional name runs it again under this name: every guard makes that a no-op apart from re-creating the content-type CHECK below.
--
-- WHAT THIS ADDS
--   intake schema
--     intake.Intakes               one intake: project, mailbox connection, folder, processed action, filters, poll interval, target (queue or workflow), status.
--     intake.IntakeCycles          one poll cycle of the Runner; the Credential Broker reads it to grant the cycle's run-less lease (EI-C05).
--     intake.IntakeMailboxState    UIDVALIDITY, watermark and failure streak of an intake (EI-C33).
--     intake.Messages              one row per mailbox message: identity (IntakeId, UidValidity, Uid) or (IntakeId, ProviderMessageId), insert-first claim with a
--                                  ClaimToken (EI-C29), state machine Claimed -> Stored -> Delivered (or Refused, Skipped, Failed), payload, outbox for the dispatcher (EI-C36).
--                                  NOT append-only: SenderAddress is nulled after the retention period and rows may be deleted (EI-C48).
--     intake.MessageAttachments    the stored attachments of a message (artifact id, sanitised display name, canonical type, size, plaintext SHA-256; EI-C27).
--     intake.MessageArtifactGrants a run that claims the queue item of a message may read that message's artifacts (Q1, architect decision).
--     intake.TenantRateCounters    per-tenant message and byte counters per window (EI-C41).
--     intake.MailboxJobs           the mailbox connection's Test and Discover jobs (ids only from the caller; the Runner claims and runs them; EI-C03), with the
--                                  revision's details SNAPSHOT copied at insert so the Runner and the Broker use the same server (EI-R01).
--   intake.Messages.NextDispatchAt / DispatchAttempts  the dispatcher's per-message backoff (EI-R02).
--   connectors.MailboxConnectionDetails  protocol, server, port, security mode or Graph mailbox of a mailbox connection revision (no secret, no user name; EI-C01).
--   execution.RunHistory.IntakeMessageId the message a run was started from (written with the run row, before the orchestration is scheduled; Q1); UNIQUE when
--                                     set (UX_RunHistory_IntakeMessage: one message, one run; EI-R03).
--   artifacts.Artifacts               RunId becomes NULLable, + IntakeMessageId; CHECK exactly one owner; the content-type CHECK keeps 0058's five types for every
--                                     artifact (JSON and the browser engine's evidence: PNG, JPEG, zip, octet-stream) and adds the four other canonical intake types
--                                     (PDF, TIFF, CSV, XLSX) for intake rows only; the guard trigger checks the message's tenant too (Q1, EI-C27).
--   security.CredentialLeases         + IntakeCycleId and MailboxJobId; the owner CHECK becomes exactly one of five; one open lease per cycle and per job (EI-C05).
--   Permissions                       intake.manage (Admin only, Q3); service account email-intake holding ONLY svc.queues.add-for-intake and svc.runs.start-for-intake;
--                                     svc.credentials.probe already belongs to agent-runner and covers the intake lease (EI-C39).
--   registry.AllowedCredentialScopes  demo scope Mailbox/mailbox-intake (operator data).
--
-- GRANTS: app_role gets SELECT, INSERT, UPDATE, DELETE on SCHEMA::intake. The deny-only roles: the Runner may not create, edit or delete intakes or grants; the Platform
-- API may not insert messages, attachments or cycles (only the dispatcher's state transitions are updates).
-- REVERSE (manual): drop the intake schema objects; DROP TABLE connectors.MailboxConnectionDetails; drop the new columns, indexes and constraints of
--          execution.RunHistory, artifacts.Artifacts (restore RunId NOT NULL after deleting intake artifacts, restore 0058's five-type CK_Artifacts_ContentType) and
--          security.CredentialLeases (restore the three-owner CHECK); delete the permission, service account and scope rows.

IF SCHEMA_ID('intake') IS NULL
    EXEC('CREATE SCHEMA intake');
GO

-- ===================================================================================================================
-- connectors.MailboxConnectionDetails
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.MailboxConnectionDetails', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.MailboxConnectionDetails (
        TenantId       UNIQUEIDENTIFIER NOT NULL,
        ConnectionId   UNIQUEIDENTIFIER NOT NULL,
        RevisionId     UNIQUEIDENTIFIER NOT NULL,
        Protocol       NVARCHAR(10)     NOT NULL,
        ServerName     NVARCHAR(253)    NULL, -- IMAP only; shape and operator lists live in code (MailboxTargetPolicy)
        Port           INT              NOT NULL,
        SecurityMode   NVARCHAR(20)     NULL, -- IMAP only: implicitTls or startTls (no plaintext mode exists)
        MailboxAddress NVARCHAR(320)    NULL, -- Graph only: the one mailbox (an identifier, not a secret)
        CreatedAt      DATETIME2        NOT NULL CONSTRAINT DF_MailboxConnectionDetails_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_MailboxConnectionDetails PRIMARY KEY (TenantId, ConnectionId, RevisionId),
        CONSTRAINT FK_MailboxConnectionDetails_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT FK_MailboxConnectionDetails_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId),
        CONSTRAINT CK_MailboxConnectionDetails_Port CHECK (Port BETWEEN 1 AND 65535),
        CONSTRAINT CK_MailboxConnectionDetails_Shape CHECK (
            (Protocol = N'imap' AND ServerName IS NOT NULL AND LEN(ServerName) BETWEEN 1 AND 253 AND SecurityMode IN (N'implicitTls', N'startTls') AND MailboxAddress IS NULL)
         OR (Protocol = N'graph' AND ServerName IS NULL AND SecurityMode IS NULL AND MailboxAddress IS NOT NULL AND LEN(MailboxAddress) BETWEEN 3 AND 320 AND Port = 443))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_MailboxConnectionDetails_Revision' AND object_id = OBJECT_ID(N'connectors.MailboxConnectionDetails'))
    CREATE INDEX IX_MailboxConnectionDetails_Revision ON connectors.MailboxConnectionDetails (ConnectionId, RevisionId);
GO

-- Details are written only while the revision is a Draft and freeze with it (the relational details rule).
CREATE OR ALTER TRIGGER connectors.TR_MailboxConnectionDetails_DraftOnly
ON connectors.MailboxConnectionDetails
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) AND (UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RevisionId))
        THROW 50490, 'connectors.MailboxConnectionDetails: the tenant, connection and revision of a details row cannot change.', 1;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN connectors.ConnectionRevisions r WITH (HOLDLOCK) ON r.ConnectionId = i.ConnectionId AND r.RevisionId = i.RevisionId
        WHERE r.Status <> N'Draft' OR r.TenantId <> i.TenantId)
        THROW 50491, 'connectors.MailboxConnectionDetails: details can only be written for a Draft revision of the same tenant.', 1;
END;
GO

-- ===================================================================================================================
-- intake.Intakes
-- ===================================================================================================================
IF OBJECT_ID(N'intake.Intakes', N'U') IS NULL
BEGIN
    CREATE TABLE intake.Intakes (
        IntakeId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Intakes PRIMARY KEY CONSTRAINT DF_Intakes_Id DEFAULT NEWID(),
        TenantId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_Intakes_Tenant REFERENCES tenancy.Tenants (TenantId),
        ProjectId           UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_Intakes_Project REFERENCES projects.Projects (ProjectId),
        ConnectionId        UNIQUEIDENTIFIER NOT NULL,
        Name                NVARCHAR(200)    NOT NULL,
        Status              NVARCHAR(20)     NOT NULL CONSTRAINT DF_Intakes_Status DEFAULT N'Stopped',
        PausedReason        NVARCHAR(40)     NULL,
        Folder              NVARCHAR(255)    NOT NULL,
        ProcessedAction     NVARCHAR(20)     NOT NULL,
        MoveFolder          NVARCHAR(255)    NULL,
        FromFilter          NVARCHAR(254)    NULL,
        SubjectContains     NVARCHAR(200)    NULL,
        HasAttachment       BIT              NOT NULL CONSTRAINT DF_Intakes_HasAttachment DEFAULT 0,
        PollIntervalSeconds INT              NOT NULL CONSTRAINT DF_Intakes_Poll DEFAULT 120,
        MaxMessagesPerCycle INT              NOT NULL CONSTRAINT DF_Intakes_Max DEFAULT 50,
        AllowedKinds        NVARCHAR(100)    NULL, -- NULL = the default allow-list (PDF, PNG, JPEG, TIFF, CSV, XLSX)
        TargetKind          NVARCHAR(20)     NOT NULL,
        TargetQueueId       UNIQUEIDENTIFIER NULL CONSTRAINT FK_Intakes_Queue REFERENCES queues.WorkQueues (QueueId),
        TargetWorkflowId    UNIQUEIDENTIFIER NULL,
        CreatedBy           UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_Intakes_CreatedBy REFERENCES tenancy.Users (UserId),
        CreatedAt           DATETIME2        NOT NULL CONSTRAINT DF_Intakes_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt           DATETIME2        NOT NULL CONSTRAINT DF_Intakes_UpdatedAt DEFAULT SYSUTCDATETIME(),
        LastCycleAt         DATETIME2        NULL,
        [RowVersion]        ROWVERSION       NOT NULL,
        CONSTRAINT FK_Intakes_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT UQ_Intakes_Tenant_Name UNIQUE (TenantId, Name),
        CONSTRAINT UQ_Intakes_Tenant_Id UNIQUE (TenantId, IntakeId),
        CONSTRAINT CK_Intakes_Name CHECK (LEN(Name) BETWEEN 1 AND 200),
        CONSTRAINT CK_Intakes_Status CHECK (Status IN (N'Stopped', N'Running', N'Paused')),
        CONSTRAINT CK_Intakes_PausedReason CHECK ((Status = N'Paused' AND PausedReason IS NOT NULL) OR (Status <> N'Paused' AND PausedReason IS NULL)),
        CONSTRAINT CK_Intakes_ProcessedAction CHECK ((ProcessedAction = N'Keyword' AND MoveFolder IS NULL) OR (ProcessedAction = N'Move' AND MoveFolder IS NOT NULL)),
        CONSTRAINT CK_Intakes_Poll CHECK (PollIntervalSeconds BETWEEN 60 AND 86400),
        CONSTRAINT CK_Intakes_Max CHECK (MaxMessagesPerCycle BETWEEN 1 AND 50),
        CONSTRAINT CK_Intakes_Target CHECK (
            (TargetKind = N'Queue' AND TargetQueueId IS NOT NULL AND TargetWorkflowId IS NULL)
         OR (TargetKind = N'Workflow' AND TargetWorkflowId IS NOT NULL AND TargetQueueId IS NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Intakes_Project' AND object_id = OBJECT_ID(N'intake.Intakes'))
    CREATE INDEX IX_Intakes_Project ON intake.Intakes (TenantId, ProjectId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Intakes_Running' AND object_id = OBJECT_ID(N'intake.Intakes'))
    CREATE INDEX IX_Intakes_Running ON intake.Intakes (Status) INCLUDE (TenantId, LastCycleAt) WHERE Status = N'Running';
GO

-- ===================================================================================================================
-- intake.IntakeCycles, intake.IntakeMailboxState
-- ===================================================================================================================
IF OBJECT_ID(N'intake.IntakeCycles', N'U') IS NULL
BEGIN
    CREATE TABLE intake.IntakeCycles (
        IntakeCycleId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_IntakeCycles PRIMARY KEY CONSTRAINT DF_IntakeCycles_Id DEFAULT NEWID(),
        TenantId      UNIQUEIDENTIFIER NOT NULL,
        IntakeId      UNIQUEIDENTIFIER NOT NULL,
        Status        NVARCHAR(20)     NOT NULL CONSTRAINT DF_IntakeCycles_Status DEFAULT N'Running',
        StartedAt     DATETIME2        NOT NULL CONSTRAINT DF_IntakeCycles_StartedAt DEFAULT SYSUTCDATETIME(),
        CompletedAt   DATETIME2        NULL,
        ResultCode    NVARCHAR(40)     NULL,
        Listed        INT              NOT NULL CONSTRAINT DF_IntakeCycles_Listed DEFAULT 0,
        StoredCount   INT              NOT NULL CONSTRAINT DF_IntakeCycles_Stored DEFAULT 0,
        RefusedCount  INT              NOT NULL CONSTRAINT DF_IntakeCycles_Refused DEFAULT 0,
        SkippedCount  INT              NOT NULL CONSTRAINT DF_IntakeCycles_Skipped DEFAULT 0,
        RunnerInstance NVARCHAR(100)   NULL,
        CONSTRAINT FK_IntakeCycles_Intake FOREIGN KEY (TenantId, IntakeId) REFERENCES intake.Intakes (TenantId, IntakeId) ON DELETE CASCADE,
        CONSTRAINT CK_IntakeCycles_Status CHECK ((Status = N'Running' AND CompletedAt IS NULL) OR (Status = N'Completed' AND CompletedAt IS NOT NULL AND ResultCode IS NOT NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IntakeCycles_Intake' AND object_id = OBJECT_ID(N'intake.IntakeCycles'))
    CREATE INDEX IX_IntakeCycles_Intake ON intake.IntakeCycles (IntakeId, StartedAt DESC);
GO

IF OBJECT_ID(N'intake.IntakeMailboxState', N'U') IS NULL
BEGIN
    CREATE TABLE intake.IntakeMailboxState (
        IntakeId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_IntakeMailboxState PRIMARY KEY
                            CONSTRAINT FK_IntakeMailboxState_Intake REFERENCES intake.Intakes (IntakeId) ON DELETE CASCADE,
        UidValidity         BIGINT           NOT NULL,
        HighestUid          BIGINT           NOT NULL CONSTRAINT DF_IntakeMailboxState_HighestUid DEFAULT 0,
        ConsecutiveFailures INT              NOT NULL CONSTRAINT DF_IntakeMailboxState_Failures DEFAULT 0,
        UpdatedAt           DATETIME2        NOT NULL CONSTRAINT DF_IntakeMailboxState_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_IntakeMailboxState_Values CHECK (UidValidity >= 0 AND HighestUid >= 0 AND ConsecutiveFailures >= 0)
    );
END
GO

-- ===================================================================================================================
-- intake.Messages, intake.MessageAttachments, intake.MessageArtifactGrants
-- ===================================================================================================================
IF OBJECT_ID(N'intake.Messages', N'U') IS NULL
BEGIN
    CREATE TABLE intake.Messages (
        MessageId             UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_IntakeMessages PRIMARY KEY CONSTRAINT DF_IntakeMessages_Id DEFAULT NEWID(),
        TenantId              UNIQUEIDENTIFIER NOT NULL,
        ProjectId             UNIQUEIDENTIFIER NOT NULL,
        IntakeId              UNIQUEIDENTIFIER NOT NULL,
        UidValidity           BIGINT           NOT NULL,
        Uid                   BIGINT           NOT NULL,
        ProviderMessageId     NVARCHAR(400)    NULL, -- Graph immutable id (IMAP rows: NULL)
        State                 NVARCHAR(20)     NOT NULL,
        ReasonCode            NVARCHAR(40)     NULL,
        ClaimToken            UNIQUEIDENTIFIER NULL, -- NULL = released (claimable at once)
        ClaimedAt             DATETIME2        NULL,
        Attempts              INT              NOT NULL CONSTRAINT DF_IntakeMessages_Attempts DEFAULT 1,
        ContentSha256         CHAR(64)         NULL,
        MessageIdHeaderSha256 CHAR(64)         NULL,
        SenderAddress         NVARCHAR(320)    NULL, -- personal data, nulled after EmailIntake:SenderRetentionDays (EI-C48)
        SenderDomain          NVARCHAR(253)    NULL,
        ReceivedAt            DATETIME2        NULL,
        SizeBytes             BIGINT           NOT NULL CONSTRAINT DF_IntakeMessages_Size DEFAULT 0,
        PayloadJson           NVARCHAR(MAX)    NULL,
        AttachmentsAccepted   INT              NOT NULL CONSTRAINT DF_IntakeMessages_Accepted DEFAULT 0,
        AttachmentsRefused    INT              NOT NULL CONSTRAINT DF_IntakeMessages_RefusedCount DEFAULT 0,
        StoredAt              DATETIME2        NULL,
        ServerMarkedAt        DATETIME2        NULL,
        DeliveredAt           DATETIME2        NULL,
        QueueItemId           UNIQUEIDENTIFIER NULL,
        RunId                 UNIQUEIDENTIFIER NULL,
        NextDispatchAt        DATETIME2        NULL, -- EI-R02: a transient dispatch failure (or the tenant's run quota) defers the message until then
        DispatchAttempts      INT              NOT NULL CONSTRAINT DF_IntakeMessages_DispatchAttempts DEFAULT 0,
        CreatedAt             DATETIME2        NOT NULL CONSTRAINT DF_IntakeMessages_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_IntakeMessages_Intake FOREIGN KEY (TenantId, IntakeId) REFERENCES intake.Intakes (TenantId, IntakeId),
        CONSTRAINT UQ_IntakeMessages_Tenant_Id UNIQUE (TenantId, MessageId),
        CONSTRAINT CK_IntakeMessages_State CHECK (State IN (N'Claimed', N'Stored', N'Delivered', N'Refused', N'Skipped', N'Failed')),
        CONSTRAINT CK_IntakeMessages_Payload CHECK (PayloadJson IS NULL OR (ISJSON(PayloadJson) = 1 AND DATALENGTH(PayloadJson) <= 1048576)),
        CONSTRAINT CK_IntakeMessages_Stored CHECK (State NOT IN (N'Stored', N'Delivered') OR (PayloadJson IS NOT NULL AND StoredAt IS NOT NULL AND ContentSha256 IS NOT NULL)),
        CONSTRAINT CK_IntakeMessages_Delivered CHECK (State <> N'Delivered' OR (DeliveredAt IS NOT NULL AND (QueueItemId IS NOT NULL OR RunId IS NOT NULL))),
        CONSTRAINT CK_IntakeMessages_Reason CHECK (State NOT IN (N'Refused', N'Skipped', N'Failed') OR ReasonCode IS NOT NULL),
        CONSTRAINT CK_IntakeMessages_Sha CHECK (
            (ContentSha256 IS NULL OR ContentSha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%')
        AND (MessageIdHeaderSha256 IS NULL OR MessageIdHeaderSha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_IntakeMessages_Uid' AND object_id = OBJECT_ID(N'intake.Messages'))
    -- EI-C29: the IMAP identity (filtered index: clients run with QUOTED_IDENTIFIER ON).
    CREATE UNIQUE INDEX UX_IntakeMessages_Uid ON intake.Messages (IntakeId, UidValidity, Uid) WHERE ProviderMessageId IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_IntakeMessages_Provider' AND object_id = OBJECT_ID(N'intake.Messages'))
    -- EI-C29: the Graph identity.
    CREATE UNIQUE INDEX UX_IntakeMessages_Provider ON intake.Messages (IntakeId, ProviderMessageId) WHERE ProviderMessageId IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IntakeMessages_Content' AND object_id = OBJECT_ID(N'intake.Messages'))
    CREATE INDEX IX_IntakeMessages_Content ON intake.Messages (IntakeId, ContentSha256) INCLUDE (State) WHERE ContentSha256 IS NOT NULL;
GO

-- EI-R02: the dispatch backoff columns on a database that created intake.Messages before they existed.
IF COL_LENGTH(N'intake.Messages', N'NextDispatchAt') IS NULL
    ALTER TABLE intake.Messages ADD NextDispatchAt DATETIME2 NULL;
GO

IF COL_LENGTH(N'intake.Messages', N'DispatchAttempts') IS NULL
    ALTER TABLE intake.Messages ADD DispatchAttempts INT NOT NULL CONSTRAINT DF_IntakeMessages_DispatchAttempts DEFAULT 0;
GO

-- The dispatcher's outbox (EI-C36; EI-R02 adds NextDispatchAt to the included columns: an index without it is replaced).
IF EXISTS (SELECT 1 FROM sys.indexes i WHERE i.name = N'IX_IntakeMessages_Outbox' AND i.object_id = OBJECT_ID(N'intake.Messages')
           AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                           WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1 AND c.name = N'NextDispatchAt'))
    DROP INDEX IX_IntakeMessages_Outbox ON intake.Messages;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IntakeMessages_Outbox' AND object_id = OBJECT_ID(N'intake.Messages'))
    CREATE INDEX IX_IntakeMessages_Outbox ON intake.Messages (StoredAt) INCLUDE (TenantId, IntakeId, NextDispatchAt) WHERE State = N'Stored';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_IntakeMessages_Recent' AND object_id = OBJECT_ID(N'intake.Messages'))
    CREATE INDEX IX_IntakeMessages_Recent ON intake.Messages (TenantId, IntakeId, CreatedAt DESC) INCLUDE (State, ReasonCode, SenderDomain);
GO

IF OBJECT_ID(N'intake.MessageAttachments', N'U') IS NULL
BEGIN
    CREATE TABLE intake.MessageAttachments (
        MessageId   UNIQUEIDENTIFIER NOT NULL,
        ArtifactId  UNIQUEIDENTIFIER NOT NULL,
        TenantId    UNIQUEIDENTIFIER NOT NULL,
        Ordinal     INT              NOT NULL,
        FileName    NVARCHAR(120)    NOT NULL, -- sanitised display name only (EI-C26), never a storage key
        ContentType NVARCHAR(100)    NOT NULL,
        SizeBytes   BIGINT           NOT NULL,
        Sha256      CHAR(64)         NOT NULL,
        CONSTRAINT PK_IntakeMessageAttachments PRIMARY KEY (MessageId, ArtifactId),
        CONSTRAINT FK_IntakeMessageAttachments_Message FOREIGN KEY (TenantId, MessageId) REFERENCES intake.Messages (TenantId, MessageId) ON DELETE CASCADE,
        CONSTRAINT CK_IntakeMessageAttachments_Size CHECK (SizeBytes BETWEEN 0 AND 15728640),
        CONSTRAINT CK_IntakeMessageAttachments_Sha CHECK (Sha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%')
    );
END
GO

IF OBJECT_ID(N'intake.MessageArtifactGrants', N'U') IS NULL
BEGIN
    CREATE TABLE intake.MessageArtifactGrants (
        TenantId  UNIQUEIDENTIFIER NOT NULL,
        MessageId UNIQUEIDENTIFIER NOT NULL,
        RunId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_MessageArtifactGrants_Run REFERENCES execution.RunHistory (RunId),
        GrantedAt DATETIME2        NOT NULL CONSTRAINT DF_MessageArtifactGrants_At DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_MessageArtifactGrants PRIMARY KEY (MessageId, RunId),
        CONSTRAINT FK_MessageArtifactGrants_Message FOREIGN KEY (TenantId, MessageId) REFERENCES intake.Messages (TenantId, MessageId) ON DELETE CASCADE
    );
END
GO

-- ===================================================================================================================
-- intake.TenantRateCounters, intake.MailboxJobs
-- ===================================================================================================================
IF OBJECT_ID(N'intake.TenantRateCounters', N'U') IS NULL
BEGIN
    CREATE TABLE intake.TenantRateCounters (
        TenantId    UNIQUEIDENTIFIER NOT NULL,
        WindowKind  NVARCHAR(10)     NOT NULL,
        WindowStart DATETIME2        NOT NULL,
        Messages    INT              NOT NULL,
        Bytes       BIGINT           NOT NULL,
        CONSTRAINT PK_TenantRateCounters PRIMARY KEY (TenantId, WindowKind, WindowStart),
        CONSTRAINT CK_TenantRateCounters_Kind CHECK (WindowKind IN (N'minute', N'hour')),
        CONSTRAINT CK_TenantRateCounters_Values CHECK (Messages >= 0 AND Bytes >= 0)
    );
END
GO

IF OBJECT_ID(N'intake.MailboxJobs', N'U') IS NULL
BEGIN
    CREATE TABLE intake.MailboxJobs (
        JobId             UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_MailboxJobs PRIMARY KEY CONSTRAINT DF_MailboxJobs_Id DEFAULT NEWID(),
        TenantId          UNIQUEIDENTIFIER NOT NULL,
        ConnectionId      UNIQUEIDENTIFIER NOT NULL,
        RevisionId        UNIQUEIDENTIFIER NOT NULL,
        Kind              NVARCHAR(20)     NOT NULL,
        RequestedBy       UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_MailboxJobs_RequestedBy REFERENCES tenancy.Users (UserId),
        RequestedAt       DATETIME2        NOT NULL CONSTRAINT DF_MailboxJobs_RequestedAt DEFAULT SYSUTCDATETIME(),
        Status            NVARCHAR(20)     NOT NULL CONSTRAINT DF_MailboxJobs_Status DEFAULT N'Pending',
        ClaimedAt         DATETIME2        NULL,
        ClaimedBy         NVARCHAR(100)    NULL,
        CompletedAt       DATETIME2        NULL,
        ResultCode        NVARCHAR(40)     NULL,
        KeywordsSupported BIT              NULL,
        MoveSupported     BIT              NULL,
        FoldersJson       NVARCHAR(MAX)    NULL, -- Discover: at most 200 sanitised folder names
        -- EI-R01: the revision's mailbox details copied at insert; the Runner dials and the Broker decides on THESE values (NULL: the revision had no details).
        Protocol          NVARCHAR(10)     NULL,
        ServerName        NVARCHAR(253)    NULL,
        Port              INT              NULL,
        SecurityMode      NVARCHAR(20)     NULL,
        MailboxAddress    NVARCHAR(320)    NULL,
        CONSTRAINT FK_MailboxJobs_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT FK_MailboxJobs_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId),
        CONSTRAINT CK_MailboxJobs_Kind CHECK (Kind IN (N'Test', N'Discover')),
        CONSTRAINT CK_MailboxJobs_Status CHECK (
            (Status = N'Pending'   AND ClaimedAt IS NULL     AND CompletedAt IS NULL     AND ResultCode IS NULL)
         OR (Status = N'Running'   AND ClaimedAt IS NOT NULL AND CompletedAt IS NULL     AND ResultCode IS NULL)
         OR (Status = N'Completed' AND ClaimedAt IS NOT NULL AND CompletedAt IS NOT NULL AND ResultCode IS NOT NULL)
         OR (Status = N'Expired'   AND CompletedAt IS NOT NULL)),
        CONSTRAINT CK_MailboxJobs_Folders CHECK (FoldersJson IS NULL OR (ISJSON(FoldersJson) = 1 AND DATALENGTH(FoldersJson) <= 131072))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_MailboxJobs_Pending' AND object_id = OBJECT_ID(N'intake.MailboxJobs'))
    CREATE INDEX IX_MailboxJobs_Pending ON intake.MailboxJobs (RequestedAt) WHERE Status = N'Pending';
GO

-- EI-R01: the details snapshot on a database that created intake.MailboxJobs before it existed (one column per batch, each guarded).
IF COL_LENGTH(N'intake.MailboxJobs', N'Protocol') IS NULL
    ALTER TABLE intake.MailboxJobs ADD Protocol NVARCHAR(10) NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'ServerName') IS NULL
    ALTER TABLE intake.MailboxJobs ADD ServerName NVARCHAR(253) NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'Port') IS NULL
    ALTER TABLE intake.MailboxJobs ADD Port INT NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'SecurityMode') IS NULL
    ALTER TABLE intake.MailboxJobs ADD SecurityMode NVARCHAR(20) NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'MailboxAddress') IS NULL
    ALTER TABLE intake.MailboxJobs ADD MailboxAddress NVARCHAR(320) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_MailboxJobs_Snapshot' AND parent_object_id = OBJECT_ID(N'intake.MailboxJobs'))
    ALTER TABLE intake.MailboxJobs ADD CONSTRAINT CK_MailboxJobs_Snapshot CHECK (
        (Protocol IS NULL AND ServerName IS NULL AND Port IS NULL AND SecurityMode IS NULL AND MailboxAddress IS NULL)
     OR (Protocol = N'imap' AND ServerName IS NOT NULL AND Port BETWEEN 1 AND 65535 AND SecurityMode IN (N'implicitTls', N'startTls') AND MailboxAddress IS NULL)
     OR (Protocol = N'graph' AND ServerName IS NULL AND SecurityMode IS NULL AND MailboxAddress IS NOT NULL AND Port = 443));
GO

-- ===================================================================================================================
-- execution.RunHistory.IntakeMessageId (Q1); EI-R03: one message, one run (UNIQUE filtered index; the draft's non-unique index is replaced)
-- ===================================================================================================================
IF COL_LENGTH(N'execution.RunHistory', N'IntakeMessageId') IS NULL
    ALTER TABLE execution.RunHistory ADD IntakeMessageId UNIQUEIDENTIFIER NULL;
GO

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunHistory_IntakeMessage' AND object_id = OBJECT_ID(N'execution.RunHistory'))
    DROP INDEX IX_RunHistory_IntakeMessage ON execution.RunHistory;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RunHistory_IntakeMessage' AND object_id = OBJECT_ID(N'execution.RunHistory'))
    CREATE UNIQUE INDEX UX_RunHistory_IntakeMessage ON execution.RunHistory (IntakeMessageId) WHERE IntakeMessageId IS NOT NULL;
GO

-- ===================================================================================================================
-- artifacts.Artifacts: an artifact belongs to a run OR to an intake message (Q1, EI-C27)
-- ===================================================================================================================
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'artifacts.Artifacts') AND name = N'RunId' AND is_nullable = 0)
BEGIN
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_Run' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
        DROP INDEX IX_Artifacts_Run ON artifacts.Artifacts;
    ALTER TABLE artifacts.Artifacts ALTER COLUMN RunId UNIQUEIDENTIFIER NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_Run' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
    CREATE INDEX IX_Artifacts_Run ON artifacts.Artifacts (RunId) INCLUDE (SizeBytes, State) WHERE State <> N'Deleted';
GO

IF COL_LENGTH(N'artifacts.Artifacts', N'IntakeMessageId') IS NULL
    ALTER TABLE artifacts.Artifacts ADD IntakeMessageId UNIQUEIDENTIFIER NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Artifacts_Owner' AND parent_object_id = OBJECT_ID(N'artifacts.Artifacts'))
    ALTER TABLE artifacts.Artifacts ADD CONSTRAINT CK_Artifacts_Owner CHECK (
        (RunId IS NOT NULL AND IntakeMessageId IS NULL) OR (RunId IS NULL AND IntakeMessageId IS NOT NULL));
GO

-- The content types (ArtifactContentTypes repeats the list): 0058's five for any artifact, plus the four email attachment types for an intake row only. Nothing a
-- browser would render from our origin; binary collation, so exact and lower-case. The drop is guarded by the definition (both the intake marker and 0058's zip
-- type must be present), so the provisional draft's CHECK (intake types, no zip) and 0058's (no intake) are replaced, and a second run changes nothing.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Artifacts_ContentType' AND parent_object_id = OBJECT_ID(N'artifacts.Artifacts')
           AND (definition NOT LIKE N'%IntakeMessageId%' OR definition NOT LIKE N'%application/zip%' OR definition NOT LIKE N'%image/tiff%'))
    ALTER TABLE artifacts.Artifacts DROP CONSTRAINT CK_Artifacts_ContentType;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Artifacts_ContentType' AND parent_object_id = OBJECT_ID(N'artifacts.Artifacts'))
    ALTER TABLE artifacts.Artifacts WITH CHECK ADD CONSTRAINT CK_Artifacts_ContentType CHECK (
        ContentType COLLATE Latin1_General_BIN IN (N'application/json', N'image/png', N'image/jpeg', N'application/zip', N'application/octet-stream')
     OR (IntakeMessageId IS NOT NULL
         AND ContentType COLLATE Latin1_General_BIN IN (N'application/pdf', N'image/tiff', N'text/csv', N'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet')));
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Artifacts_IntakeMessage' AND object_id = OBJECT_ID(N'artifacts.Artifacts'))
    CREATE INDEX IX_Artifacts_IntakeMessage ON artifacts.Artifacts (IntakeMessageId) INCLUDE (SizeBytes, State) WHERE IntakeMessageId IS NOT NULL;
GO

CREATE OR ALTER TRIGGER artifacts.TR_Artifacts_Guard
ON artifacts.Artifacts
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted) AND UPDATE(ArtifactId)
        THROW 50382, 'artifacts.Artifacts: the artifact id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        LEFT JOIN execution.RunHistory r ON r.RunId = i.RunId
        LEFT JOIN intake.Messages m ON m.MessageId = i.IntakeMessageId
        LEFT JOIN projects.Projects p ON p.ProjectId = i.ProjectId
        LEFT JOIN agents.ToolVersions tv ON tv.ToolVersionId = i.ToolVersionId
        LEFT JOIN agents.Tools t ON t.ToolId = tv.ToolId
        WHERE r.TenantId <> i.TenantId
           OR (i.IntakeMessageId IS NOT NULL AND (m.MessageId IS NULL OR m.TenantId <> i.TenantId OR m.ProjectId <> i.ProjectId OR i.ProjectId IS NULL))
           OR (i.ProjectId IS NOT NULL AND p.TenantId <> i.TenantId)
           OR (i.ToolVersionId IS NOT NULL AND t.TenantId <> i.TenantId))
        THROW 50381, 'artifacts.Artifacts: the run, intake message, project and tool version must belong to the artifact''s tenant.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.ArtifactId = d.ArtifactId
        WHERE EXISTS (
            SELECT d.TenantId, d.ProjectId, d.RunId, d.IntakeMessageId, d.NodeKey, d.ToolVersionId, d.CreatedAt, d.SizeBytes, d.RecordCount, CONVERT(VARBINARY(MAX), d.ContentType)
            EXCEPT
            SELECT i.TenantId, i.ProjectId, i.RunId, i.IntakeMessageId, i.NodeKey, i.ToolVersionId, i.CreatedAt, i.SizeBytes, i.RecordCount, CONVERT(VARBINARY(MAX), i.ContentType))
          OR (d.State <> N'Pending'
              AND EXISTS (SELECT CONVERT(VARBINARY(MAX), d.CiphertextSha256), d.ContentNonce EXCEPT SELECT CONVERT(VARBINARY(MAX), i.CiphertextSha256), i.ContentNonce)))
        THROW 50382, 'artifacts.Artifacts: identity and committed content cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.ArtifactId = d.ArtifactId
        WHERE (CASE d.State WHEN N'Pending' THEN 0 WHEN N'Committed' THEN 1 ELSE 2 END)
            > (CASE i.State WHEN N'Pending' THEN 0 WHEN N'Committed' THEN 1 ELSE 2 END))
        THROW 50383, 'artifacts.Artifacts: the state can only move forward.', 1;
END;
GO

-- ===================================================================================================================
-- security.CredentialLeases: the run-less lease of an intake cycle and of a mailbox job (EI-C05)
-- ===================================================================================================================
IF COL_LENGTH(N'security.CredentialLeases', N'IntakeCycleId') IS NULL
    ALTER TABLE security.CredentialLeases ADD IntakeCycleId UNIQUEIDENTIFIER NULL;
GO

IF COL_LENGTH(N'security.CredentialLeases', N'MailboxJobId') IS NULL
    ALTER TABLE security.CredentialLeases ADD MailboxJobId UNIQUEIDENTIFIER NULL;
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_CredentialLeases_Owner' AND parent_object_id = OBJECT_ID(N'security.CredentialLeases')
           AND definition NOT LIKE N'%MailboxJobId%')
    ALTER TABLE security.CredentialLeases DROP CONSTRAINT CK_CredentialLeases_Owner;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_CredentialLeases_Owner' AND parent_object_id = OBJECT_ID(N'security.CredentialLeases'))
    ALTER TABLE security.CredentialLeases ADD CONSTRAINT CK_CredentialLeases_Owner CHECK (
        (CASE WHEN RunId IS NOT NULL THEN 1 ELSE 0 END) + (CASE WHEN ConnectionTestId IS NOT NULL THEN 1 ELSE 0 END) + (CASE WHEN RelationalJobId IS NOT NULL THEN 1 ELSE 0 END)
      + (CASE WHEN IntakeCycleId IS NOT NULL THEN 1 ELSE 0 END) + (CASE WHEN MailboxJobId IS NOT NULL THEN 1 ELSE 0 END) = 1);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CredentialLeases_OpenIntakeCycle' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
    CREATE UNIQUE INDEX UX_CredentialLeases_OpenIntakeCycle ON security.CredentialLeases (IntakeCycleId) WHERE IntakeCycleId IS NOT NULL AND RevokedAt IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CredentialLeases_OpenMailboxJob' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
    CREATE UNIQUE INDEX UX_CredentialLeases_OpenMailboxJob ON security.CredentialLeases (MailboxJobId) WHERE MailboxJobId IS NOT NULL AND RevokedAt IS NULL;
GO

IF EXISTS (SELECT 1 FROM sys.indexes i WHERE i.name = N'IX_CredentialLeases_Probe' AND i.object_id = OBJECT_ID(N'security.CredentialLeases')
           AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                           WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1 AND c.name = N'IntakeCycleId'))
    DROP INDEX IX_CredentialLeases_Probe ON security.CredentialLeases;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialLeases_Probe' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
    CREATE INDEX IX_CredentialLeases_Probe ON security.CredentialLeases (TenantId, IssuedAt) INCLUDE (ConnectionTestId, RelationalJobId, IntakeCycleId, MailboxJobId);
GO

IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    DENY UPDATE ON security.CredentialLeases (IntakeCycleId, MailboxJobId) TO app_role;
END
GO

-- ===================================================================================================================
-- Permissions, service account, demo scope
-- ===================================================================================================================
INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('intake.manage')) AS v (Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
INNER JOIN (VALUES ('Admin', 'intake.manage')) AS m (RoleName, PermissionCode) ON m.RoleName = r.Name
INNER JOIN tenancy.Permissions p ON p.Code = m.PermissionCode
WHERE NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO

INSERT INTO tenancy.ServicePermissions (PermissionCode, Description)
SELECT v.PermissionCode, v.Description
FROM (VALUES
    (N'svc.queues.add-for-intake', N'Add the queue item of ONE stored intake message to its intake''s target queue (email intake dispatcher).'),
    (N'svc.runs.start-for-intake', N'Start a run of ONE stored intake message''s intake target workflow (email intake dispatcher).')
) AS v(PermissionCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServicePermissions p WHERE p.PermissionCode = v.PermissionCode);
GO

INSERT INTO tenancy.ServiceAccounts (ServiceAccountId, ClientId, DisplayName)
SELECT v.Id, v.ClientId, v.DisplayName
FROM (VALUES (CONVERT(UNIQUEIDENTIFIER, '3F0A7C10-0000-4000-8000-000000000005'), N'email-intake', N'Email intake dispatcher')) AS v(Id, ClientId, DisplayName)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccounts a WHERE a.ClientId = v.ClientId)
  AND NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccounts a WHERE a.ServiceAccountId = v.Id);
GO

INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode)
SELECT a.ServiceAccountId, v.PermissionCode
FROM (VALUES
    (N'email-intake', N'svc.queues.add-for-intake'),
    (N'email-intake', N'svc.runs.start-for-intake')
) AS v(ClientId, PermissionCode)
JOIN tenancy.ServiceAccounts a ON a.ClientId = v.ClientId
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions x WHERE x.ServiceAccountId = a.ServiceAccountId AND x.PermissionCode = v.PermissionCode);
GO

INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName)
SELECT N'Mailbox', N'mailbox-intake'
WHERE NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = N'Mailbox' AND ScopeName = N'mailbox-intake');
GO

-- ===================================================================================================================
-- Grants
-- ===================================================================================================================
IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::intake TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID('runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, DELETE ON intake.Intakes TO runner_restrictions;
    DENY UPDATE ON intake.Intakes (TenantId, ProjectId, ConnectionId, Name, Folder, ProcessedAction, MoveFolder, FromFilter, SubjectContains, HasAttachment,
                                   PollIntervalSeconds, MaxMessagesPerCycle, AllowedKinds, TargetKind, TargetQueueId, TargetWorkflowId, CreatedBy, CreatedAt) TO runner_restrictions;
    -- The queue consumer (a Runner) INSERTS grants; nobody edits or deletes them. An early draft of this script denied INSERT too: the REVOKE clears that DENY on a
    -- database that ran the draft (a no-op on a fresh one), so the Runner's INSERT comes from app_role's schema grant and only UPDATE and DELETE stay denied.
    REVOKE INSERT ON intake.MessageArtifactGrants FROM runner_restrictions;
    DENY UPDATE, DELETE ON intake.MessageArtifactGrants TO runner_restrictions;
    DENY INSERT, UPDATE, DELETE ON connectors.MailboxConnectionDetails TO runner_restrictions;
    DENY INSERT, DELETE ON intake.MailboxJobs TO runner_restrictions;
    -- EI-R01: the Runner completes jobs but never changes what a job is or the details snapshot it dials.
    DENY UPDATE ON intake.MailboxJobs (TenantId, ConnectionId, RevisionId, Kind, RequestedBy, RequestedAt, Protocol, ServerName, Port, SecurityMode, MailboxAddress) TO runner_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID('platform_api_restrictions') IS NOT NULL
BEGIN
    DENY INSERT ON intake.Messages TO platform_api_restrictions;
    DENY INSERT, UPDATE, DELETE ON intake.MessageAttachments TO platform_api_restrictions;
    DENY INSERT, UPDATE, DELETE ON intake.IntakeCycles TO platform_api_restrictions;
    DENY INSERT, UPDATE, DELETE ON intake.TenantRateCounters TO platform_api_restrictions;
    DENY UPDATE ON intake.MailboxJobs (Status, ClaimedAt, ClaimedBy, CompletedAt, ResultCode, KeywordsSupported, MoveSupported, FoldersJson,
                                       Protocol, ServerName, Port, SecurityMode, MailboxAddress) TO platform_api_restrictions;
END
GO
